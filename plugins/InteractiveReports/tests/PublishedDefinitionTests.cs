using InteractiveReport.AspNetCore;
using InteractiveReport.Core.Model;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using AurorisNet.AppBlocks.InteractiveReports.DataSources;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.InteractiveReports.Reports;

namespace AurorisNet.AppBlocks.InteractiveReports.Tests;

public sealed class PublishedDefinitionTests
{
    [Fact]
    public void Owned_report_starting_view_uses_the_report_engines_table_and_composables()
    {
        var json = OwnedReports.StartingView(["id", "title"], new Dictionary<string, string> { ["id"] = "Number" },
            [new SortRule { Col = "id", Dir = SortDir.Desc }], [new FilterRule { Expr = "id > 0" }]);
        var state = System.Text.Json.JsonSerializer.Deserialize<ReportState>(json, IrJson.Options)!;
        var table = state.Tables![state.ActiveTable!];
        Assert.Equal("definition", table.From);
        var operations = table.Composables!.ToDictionary(c => c.Kind);
        Assert.Equal(["id", "title"], operations["select"].Columns);
        Assert.Equal("Number", operations["labels"].Labels!["id"]);
        Assert.Equal(SortDir.Desc, Assert.Single(operations["sort"].Sorts!).Dir);
        Assert.Equal("id > 0", Assert.Single(operations["filter"].Filters!).Expr);
    }

    [Fact]
    public void Report_nodes_are_refused_when_they_would_fail_to_run_or_bind_values_from_content()
    {
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddInteractiveReports(configuration).AddConnection("sample", _ => new SqliteConnection("Data Source=:memory:"));
        // A configured report runs its {{RowRestriction}} through a callback the site registered for it.
        services.Configure<InteractiveReportOptions>(options => options.Reports["seeded"] = new ReportDefinition { Connection = "sample", Sql = "SELECT 1 AS ID WHERE {{RowRestriction}}" });
        services.AddSingleton<DataSourceRuntime>();
        using var provider = services.AddReportBlockSupport().BuildServiceProvider();
        // An inline report reads nothing from Umbraco, so the content cache, navigation and data source catalogue stay unset.
        var catalog = new PublishedReportCatalog(null!, null!, null!, null!, provider.GetRequiredService<IOptionsMonitor<InteractiveReportOptions>>(), configuration,
            provider.GetRequiredService<DataSourceRuntime>(), provider.GetRequiredService<ReportDefinitionCompiler>(),
            new PublishedDefinitionWarnings(NullLogger<PublishedDefinitionWarnings>.Instance), NullLogger<PublishedReportCatalog>.Instance);
        (PublishedReport? Report, List<string> Errors) Read(string alias, string sql, params (string Property, string Value)[] more)
        {
            var values = new Dictionary<string, string> { ["alias"] = alias, ["connection"] = "sample", ["sql"] = sql };
            foreach (var (property, value) in more) values[property] = value;
            var errors = new List<string>();
            return (catalog.ReadReport(Guid.NewGuid(), alias, property => values.GetValueOrDefault(property), errors), errors);
        }

        var (plain, accepted) = Read("notes", "SELECT 1 AS ID", ("controls", "search Search sort"), ("defaultPageSize", "20"), ("maxPageSize", "200"),
            ("options", """{ "sourceName": "orders" }"""));
        Assert.Empty(accepted);
        Assert.Contains("application connection", Assert.Single(Read("notes", "SELECT 1 AS ID", ("connection", "UmbracoDb")).Errors));
        Assert.Equal(new[] { "search", "sort" }, plain!.Definition.Features);
        // A minus sign hides a control, on the server too. Help is the viewer's own control, which the server has no feature for.
        List<string>? Features(string controls) { var (read, errors) = Read("notes", "SELECT 1 AS ID", ("controls", controls)); Assert.Empty(errors); return read!.Definition.Features; }
        Assert.Equal(ReportFeatures.All.Except(["download", "chart"]), Features("-download -Chart"));
        Assert.Null(Features("-help"));
        Assert.Equal(["search"], Features("search help"));
        Assert.Equal(["search"], Features("search download -download -help"));
        Assert.Contains("'-sortt'", Assert.Single(Read("notes", "SELECT 1 AS ID", ("controls", "-sortt")).Errors));
        Assert.Null(plain.Definition.ContextParams);
        Assert.Null(plain.Definition.SourceName); // Another report's identity would borrow its row-access decisions.

        // No callback decides this report's marker, so Interactive Reports would refuse it on every request.
        Assert.Contains("{{RowRestriction}}", Assert.Single(Read("notes", "SELECT 1 AS ID WHERE {{RowRestriction}}").Errors));
        Assert.Empty(Read(RecentPagesReport.Name, "SELECT 1 AS ID WHERE {{RowRestriction}}").Errors);
        // A node that takes the recent pages report's name gets its placeholders filled in as the built-in definition does; others keep their text.
        Assert.Equal("SELECT v.versionDate AS EDITED_AT WHERE {{RowRestriction}}", Read(RecentPagesReport.Name, "SELECT {EditedAt} AS EDITED_AT WHERE {{RowRestriction}}").Report!.Definition.Sql);
        Assert.Equal("SELECT '{EditedAt}' AS EDITED_AT", Read("notes", "SELECT '{EditedAt}' AS EDITED_AT").Report!.Definition.Sql);
        Assert.Empty(Read("seeded", "SELECT 2 AS ID WHERE {{RowRestriction}}").Errors);

        // Access: Signed-in accounts by default; Specific groups needs a group; Report administrators sets the admin policy.
        Assert.Null(plain.MemberGroups);
        Assert.Null(plain.Definition.Authorization);
        Assert.Contains("Member group", Assert.Single(Read("notes", "SELECT 1 AS ID", ("access", PublishedReportCatalog.SpecificGroups)).Errors));
        Assert.Equal("7,8", Read("notes", "SELECT 1 AS ID", ("access", PublishedReportCatalog.SpecificGroups), ("accessGroups", "7,8")).Report!.MemberGroups);
        Assert.Null(Read("notes", "SELECT 1 AS ID", ("access", "Signed-in accounts"), ("accessGroups", "7")).Report!.MemberGroups);
        var adminsOnly = Read("notes", "SELECT 1 AS ID", ("access", PublishedReportCatalog.Administrators), ("accessGroups", "7")).Report!;
        Assert.Null(adminsOnly.MemberGroups);
        Assert.Equal(ReportAdministratorRequirement.Policy, adminsOnly.Definition.Authorization?.Policy);
        Assert.Contains("not a report access choice", Assert.Single(Read("notes", "SELECT 1 AS ID", ("access", "Everyone")).Errors));
        var ownedAdmin = OwnedReports.FromSql(Guid.NewGuid(), "Admin notes", Guid.NewGuid(),
            new ReportDefinitionSpec("admin-notes", "Admin notes", ReportAccess.Administrators), "sample", "SELECT 1 AS ID");
        Assert.Equal(PublishedReportCatalog.Administrators, ownedAdmin.Values["access"]);

        // Options JSON cannot inject or fail-open on authorization; access belongs to the Access tab.
        Assert.Contains("Report options cannot contain authorization", Assert.Single(Read("notes", "SELECT 1 AS ID",
            ("options", """{ "authorization": { "policy": "AdminsOnly" } }""")).Errors));
        Assert.Contains("Report options cannot contain authorization", Assert.Single(Read("notes", "SELECT 1 AS ID",
            ("options", """{ "authorization": { "allowAnonymous": true } }""")).Errors));
        // The built-in welcome report node keeps its backoffice content policy, including from exported uSync options, unless narrowed on Access.
        var welcomeExported = Read(RecentPagesReport.Name, "SELECT 1 AS ID WHERE {{RowRestriction}}",
            ("options", $$"""{ "authorization": { "policy": "{{RecentPagesReport.Policy}}" } }"""));
        Assert.Empty(welcomeExported.Errors);
        Assert.Equal(RecentPagesReport.Policy, welcomeExported.Report!.Definition.Authorization?.Policy);
        Assert.Equal(RecentPagesReport.Policy, Read(RecentPagesReport.Name, "SELECT 1 AS ID WHERE {{RowRestriction}}").Report!.Definition.Authorization?.Policy);
        Assert.Contains("Report options cannot contain authorization", Assert.Single(Read(RecentPagesReport.Name, "SELECT 1 AS ID WHERE {{RowRestriction}}",
            ("options", $$"""{ "authorization": { "policy": "{{RecentPagesReport.Policy}}", "allowAnonymous": true } }""")).Errors));

        Assert.Contains("'sortt'", Assert.Single(Read("notes", "SELECT 1 AS ID", ("controls", "search sortt")).Errors));
        Assert.Contains("'pivots'", Assert.Single(Read("notes", "SELECT 1 AS ID", ("options", """{ "features": ["pivots"] }""")).Errors));
        Assert.Contains("default page size (300)", Assert.Single(Read("notes", "SELECT 1 AS ID", ("defaultPageSize", "300"), ("maxPageSize", "200")).Errors));
        Assert.Contains("default page size (1500)", Assert.Single(Read("notes", "SELECT 1 AS ID", ("defaultPageSize", "1500")).Errors));
        Assert.Contains("positive", Assert.Single(Read("notes", "SELECT 1 AS ID", ("options", """{ "maxPageSize": 0 }""")).Errors));
        Assert.Contains("contextParams", Assert.Single(Read("notes", "SELECT 1 AS ID WHERE 1 = @me",
            ("options", """{ "contextParams": { "me": { "claim": "sub" } } }""")).Errors));
    }
}
