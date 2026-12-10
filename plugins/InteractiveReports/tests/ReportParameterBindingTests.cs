using System.Data.Common;
using System.Net.Http.Json;
using System.Text.Json;
using AurorisNet.AppBlocks.DataSources;
using InteractiveReport.AspNetCore;
using InteractiveReport.Client.FileDownload;
using InteractiveReport.Client.Json;
using InteractiveReport.Core.Model;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AurorisNet.AppBlocks.InteractiveReports.Tests;

/// <summary>
/// A data source's <c>:REPORT.</c> names reach Interactive Reports as its own markers, which it binds: the period's bounds, its dates,
/// the cutoff and their seconds, read as columns and written to a CSV file. The planner reads the same SQL with each bound to NULL.
/// </summary>
public sealed class ReportParameterBindingTests
{
    private const string Source = """
        SELECT ID, :REPORT.periodStart AS PERIOD_START_UTC, :REPORT.periodEnd AS PERIOD_END_UTC, :REPORT.periodFrom AS FROM_OFFICE_DATE,
            :REPORT.asOf AS EXPORT_AS_OF_UTC, :REPORT.asOfSeconds AS AS_OF_SEC, :REPORT.periodStartSeconds AS START_SEC
        FROM CASES WHERE OPENED_AT >= :REPORT.periodStart AND OPENED_AT < :REPORT.periodEnd
        """;

    [Fact]
    public async Task A_period_report_over_SQLite_binds_the_bounds_the_cutoff_and_their_seconds()
    {
        var file = Path.Combine(SiteDiagnostics.CreateTempSubdirectory("report-parameters-").FullName, "cases.db");
        var connection = $"Data Source={file};Pooling=False";
        // Stamps as Microsoft.Data.Sqlite writes a DateTime: an exact tie with a bound instant compares equal.
        await Execute(new SqliteConnection(connection), """
            CREATE TABLE CASES (ID INTEGER PRIMARY KEY, OPENED_AT TEXT NOT NULL);
            INSERT INTO CASES VALUES (1, '2026-10-31 23:59:59'), (2, '2026-11-01 00:00:00'), (3, '2026-11-15 08:30:00.5'), (4, '2026-11-20 12:00:00'), (5, '2026-11-20 12:00:01');
            """);
        await Run(() => new SqliteConnection(connection), "Sqlite", csv => {
            // Instants as Microsoft.Data.Sqlite writes a DateTime, the period's first date as a date.
            Assert.Contains("2,2026-11-01 00:00:00,2026-11-20 12:00:00,2026-11-01,2026-11-20 12:00:00,1795176000,1793491200", csv);
        });
    }

    [LocalDbFact]
    public async Task A_period_report_over_SQL_Server_binds_the_bounds_the_cutoff_and_their_seconds()
    {
        const string master = @"Server=(localdb)\MSSQLLocalDB;Integrated Security=true;Connect Timeout=90;TrustServerCertificate=true";
        SiteDiagnostics.SweepLocalDb();
        var database = "ir_prm_" + Guid.NewGuid().ToString("N")[..12];
        await Execute(new SqlConnection(master), $"CREATE DATABASE [{database}]");
        var connection = master + $";Initial Catalog={database};Pooling=false";
        try
        {
            await Execute(new SqlConnection(connection), """
                CREATE TABLE dbo.CASES (ID int PRIMARY KEY, OPENED_AT datetime2 NOT NULL);
                INSERT INTO dbo.CASES VALUES (1, '2026-10-31 23:59:59'), (2, '2026-11-01 00:00:00'), (3, '2026-11-15 08:30:00.5'), (4, '2026-11-20 12:00:00'), (5, '2026-11-20 12:00:01');
                """);
            await Run(() => new SqlConnection(connection), "SqlServer", csv => {
                Assert.Contains("2,", csv);
                Assert.Contains(",1795176000,1793491200", csv);
            });
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await Execute(new SqlConnection(master), $"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]");
        }
    }

    /// <summary>November 2026 in UTC, cut off at noon on the 20th: rows 2 and 3 fall inside it. Row 2 ties with the start, and row 4 with the end, which is exclusive.</summary>
    private static async Task Run(Func<DbConnection> open, string dialect, Action<string> checkCsv)
    {
        // AppBlocks' side: the planner reads the source with the report's values bound to NULL, and hands Interactive Reports its markers.
        var collection = new ServiceCollection();
        collection.AddLogging(); collection.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        collection.AddTestConnections(connections => connections.AddConnection("Cases", _ => open()));
        collection.AddSingleton<DataSourceRuntime>();
        await using var services = collection.BuildServiceProvider();
        var source = new DataSourceDefinition { Key = Guid.NewGuid(), Alias = "cases", Name = "Cases", Connection = "Cases", Source = Source, Access = DataSourceAccess.Public };
        var query = Assert.IsType<DataSourceReadQuery>(services.GetRequiredService<DataSourceRuntime>().PrepareQuery(source));
        Assert.Contains("PERIOD_START_UTC", query.Columns);
        Assert.Contains("AS_OF_SEC", query.Columns);
        var command = query.Preview();
        Assert.Empty(command.Parameters);

        // Interactive Reports' side: the definition declares the period, and the reader chooses November.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddInteractiveReports(builder.Configuration).AddConnection("cases", _ => open());
        builder.Services.PostConfigure<InteractiveReportOptions>(options => options.Reports["cases"] = new ReportDefinition {
            Name = "cases", Title = "Cases", Connection = "cases", Dialect = Enum.Parse<ReportDialect>(dialect), Sql = command.Sql, TimeZone = "UTC",
            Authorization = new ReportAuthorization { AllowAnonymous = true },
            Parameters = new() { ["period"] = new ReportParameterSpec { Type = ReportParameterType.Period, Label = "Office dates", Required = true,
                Default = JsonSerializer.SerializeToElement("lastMonth") } },
        });
        builder.Services.AddInteractiveReportJson();
        builder.Services.AddInteractiveReportFileDownload();
        await using var app = builder.Build();
        app.MapInteractiveReportJson("/api/reports");
        app.MapInteractiveReportFileDownload("/api/download");
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };

        var schema = await Read(await client.GetAsync("/api/reports/cases/schema"));
        Assert.Equal("period", Assert.Single(schema.GetProperty("parameters").EnumerateArray()).GetProperty("name").GetString());
        Assert.Equal("UTC", schema.GetProperty("timeZone").GetString());

        var document = new { parameters = new { period = new { from = "2026-11-01", to = "2026-11-30" } }, asOf = "2026-11-20T12:00:00Z" };
        var result = await Read(await client.PostAsJsonAsync("/api/reports/cases/query", document));
        var rows = result.GetProperty("rows").EnumerateArray().ToArray();
        // A 64-bit integer arrives as text, so a browser does not round it.
        Assert.Equal(["2", "3"], rows.Select(row => Text(row.GetProperty("ID"))));
        Assert.Equal("1795176000", Text(rows[0].GetProperty("AS_OF_SEC")));
        Assert.Equal("1793491200", Text(rows[0].GetProperty("START_SEC")));
        // The result echoes the resolved period and keeps the earlier cutoff.
        var echoed = result.GetProperty("document");
        Assert.Equal("2026-11-30", echoed.GetProperty("parameters").GetProperty("period").GetProperty("to").GetString());
        Assert.Equal("2026-11-20T12:00:00.000Z", echoed.GetProperty("asOf").GetString());

        // A download with the same document keeps that cutoff, so the file holds what the screen showed.
        using var download = await client.PostAsJsonAsync("/api/download/cases/csv", echoed);
        var csv = await download.Content.ReadAsStringAsync();
        Assert.True(download.IsSuccessStatusCode, csv);
        // The header carries Interactive Reports' default labels.
        Assert.StartsWith("Id,Period Start Utc,Period End Utc,From Office Date,Export As Of Utc,As Of Sec,Start Sec", csv.TrimStart('\uFEFF'));
        Assert.Equal(3, csv.Trim().Split('\n').Length);
        checkCsv(csv);
    }

    private static string Text(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, text);
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static async Task Execute(DbConnection connection, string sql)
    {
        await using (connection)
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }
    }
}
