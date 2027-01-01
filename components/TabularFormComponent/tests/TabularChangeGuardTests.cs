using System.Security.Claims;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Tabular;
using TabularChange = AurorisNet.AppBlocks.Tabular.TabularChange;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>What the block refuses before the engine sees a change, and the controls a direct save carries for an Anti-spam check.</summary>
public sealed class TabularChangeGuardTests
{
    [Fact]
    public void A_column_sent_twice_in_one_change_is_refused_rather_than_the_last_one_winning()
    {
        using var provider = Services(out var source);
        var block = TabularBlock.Read(alias => alias == "linkField" ? "orderId" : null);
        using var duplicated = JsonDocument.Parse("""{ "item": "Bolt", "item": "Nut" }""");
        using var single = JsonDocument.Parse("""{ "item": "Bolt" }""");
        TabularChange[] sent = [new("create", null, null, single.RootElement.Clone()), new("create", null, null, duplicated.RootElement.Clone())];

        var refused = TabularOperations.Changes(block, source, sent, out var none);
        Assert.NotNull(refused);
        Assert.Equal((422, 1, "item"), (refused.Status, refused.Index, refused.Field));
        Assert.Null(none);
        Assert.Null(TabularOperations.Changes(block, source, [sent[0]], out var accepted));
        Assert.Equal("Bolt", Assert.Single(accepted!).Values.GetProperty("item").GetString());
    }

    [Fact]
    public void A_save_carries_the_forms_other_controls_beside_its_changes()
    {
        var submission = JsonSerializer.Deserialize<TabularSubmission>(
            """{ "submissionKey": "k", "changes": [], "formData": { "cf-turnstile-response": "token" } }""", JsonSerializerOptions.Web)!;
        Assert.Equal("token", submission.FormData!.Value.GetProperty("cf-turnstile-response").GetString());
        // A runtime that sends none still binds, and a guarded form then refuses it for the missing token.
        Assert.Null(JsonSerializer.Deserialize<TabularSubmission>("""{ "submissionKey": "k", "changes": [] }""", JsonSerializerOptions.Web)!.FormData);
    }

    [Fact]
    public void A_source_that_cannot_run_tells_the_visitor_nothing_about_the_database_and_logs_the_reason()
    {
        using var provider = Services(out _);
        var runtime = provider.GetRequiredService<DataSourceRuntime>();
        SqlDataSource Broken(string table, string? handler) => new(new DataSourceDefinition {
            Key = Guid.NewGuid(), Name = "Orders lines", Alias = "orders.lines", Connection = "OrdersDb", Source = table, KeyColumns = ["LINE_ID"],
            Access = DataSourceAccess.Public, Handler = handler,
        }, runtime, new NoUsers(), []);
        var log = provider.GetRequiredService<CapturedLog>();

        foreach (var (source, reason) in new[] { (Broken("SECRET_LINES", null), "SECRET_LINES"), (Broken("ORDER_LINES", "orders.rules"), "orders.rules") })
        {
            Assert.Contains(reason, source.Problem);
            Assert.Equal("These rows are not available right now. Try again later or ask an administrator.", TabularOperations.Unavailable(source));
            Assert.Contains(log.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains(reason, StringComparison.Ordinal));
        }
    }

    private static ServiceProvider Services(out SqlDataSource source)
    {
        var file = Path.Combine(SiteDiagnostics.CreateTempSubdirectory("app-tabular-guard-").FullName, "orders.db");
        var connectionString = $"Data Source={file};Pooling=False";
        using (var connection = new SqliteConnection(connectionString))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE ORDERS (ORDER_ID INTEGER PRIMARY KEY, CUSTOMER TEXT NOT NULL);
                CREATE TABLE ORDER_LINES (LINE_ID INTEGER PRIMARY KEY, ORDER_ID INTEGER NOT NULL REFERENCES ORDERS (ORDER_ID), ITEM TEXT NOT NULL);
                """;
            command.ExecuteNonQuery();
        }
        var services = new ServiceCollection();
        var log = new CapturedLog();
        services.AddSingleton(log);
        services.AddLogging(logging => logging.AddProvider(log));
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddTestConnections(connections => connections.AddConnection("OrdersDb", _ => new SqliteConnection(connectionString)));
        services.AddSingleton<DataSourceRuntime>();
        var provider = services.BuildServiceProvider();
        var values = new Dictionary<string, object?> {
            ["alias"] = "orders.lines", ["access"] = "Public", ["connection"] = "OrdersDb", ["source"] = "ORDER_LINES", ["keyColumns"] = "LINE_ID",
            ["allowInsert"] = "1", ["allowUpdate"] = "1", ["allowDelete"] = "1",
        };
        var errors = new List<string>();
        var definition = DataSourceDefinition.Read(Guid.NewGuid(), "Orders lines", alias => values.GetValueOrDefault(alias), _ => [], errors);
        Assert.True(definition is not null, string.Join(" ", errors));
        source = new SqlDataSource(definition, provider.GetRequiredService<DataSourceRuntime>(), new NoUsers(), []);
        Assert.True(source.Problem is null, source.Problem);
        return provider;
    }

    private sealed class NoUsers : IDataSourceUserResolver
    {
        public Task<DataSourceUser?> ResolveAsync(ClaimsPrincipal principal, CancellationToken ct) => Task.FromResult<DataSourceUser?>(null);
    }
}
