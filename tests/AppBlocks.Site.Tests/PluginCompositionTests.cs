using System.Text.Json;
using System.Text.Json.Nodes;
using System.Net.Http.Json;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.Documents;
using AurorisNet.AppBlocks.Setup;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core.PropertyEditors;
using Umbraco.Cms.Core.Serialization;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.Tests;

[Collection("Standalone Umbraco")]
[Trait("Category", "Site")]
public sealed class PluginCompositionTests(PluginCompositionTests.SiteFixture fixture) : IClassFixture<PluginCompositionTests.SiteFixture>
{
    public sealed class SiteFixture : IAsyncLifetime
    {
        internal PublicSite Site { get; private set; } = null!;
        internal CapturedLog Log { get; } = new();
        // The site runs no limiter: the routes only have to name the policy for one to apply.
        public async ValueTask InitializeAsync() => Site = await PublicSite.StartAsync(includePluginPage: true, rateLimitPolicy: "visitors", log: Log);
        public ValueTask DisposeAsync() => Site.DisposeAsync();
    }

    private static string[] Baseline(string name) =>
        File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Baseline", name + ".txt"));

    [Fact]
    public void Every_recorded_definition_belongs_to_one_installed_package()
    {
        var keys = new HashSet<Guid>();
        foreach (var package in fixture.Site.Service<IEnumerable<PackageDefinitions>>())
        {
            foreach (var definition in package.Definitions("DataTypes").Concat(package.Definitions("ContentTypes")))
            {
                var key = PackageDefinitions.Key(definition);
                Assert.True(keys.Add(key), $"Duplicate definition {key} in {package.Assembly.GetName().Name}.");
            }
        }
        Assert.Equal(Baseline("definition-keys").Select(Guid.Parse).Order(), keys.Order());
    }

    [Fact]
    public async Task The_composed_site_renders_each_block_and_serves_the_recorded_routes_and_assets()
    {
        var site = fixture.Site;
        var endpoints = site.Service<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(route => "/" + route.RoutePattern.RawText!.TrimStart('/')).ToHashSet(StringComparer.Ordinal);
        Assert.Empty(Baseline("routes").Except(endpoints));
        var identity = await site.CreateMemberAsync("baseline-member");
        using var client = await site.SignedIn("member", identity.Id.ToString(), identity.Username);
        var html = await client.GetStringAsync("/baseline/");
        foreach (var marker in new[] { "data-app-form", "data-app-account-picker", "app-antispam-hp", "data-app-attachments", "data-app-schedule", "data-app-tabular", "data-app-report" })
            Assert.Contains(marker, html);
        // A report whose Empty message is blank leaves the viewer its own words, where an empty attribute would show an empty row.
        Assert.DoesNotContain(" empty-message=", html);
        foreach (var url in Baseline("assets"))
        {
            using var asset = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            Assert.True(asset.IsSuccessStatusCode, $"{url} returned {asset.StatusCode}.");
        }
    }

    [Fact]
    public void The_rate_limit_policy_covers_reports_exports_printing_and_paper_reports_but_not_the_viewers_files()
    {
        var policies = fixture.Site.Service<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .ToLookup(route => "/" + route.RoutePattern.RawText!.TrimStart('/'), route => route.Metadata.GetMetadata<Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute>()?.PolicyName);
        foreach (var route in new[] { "/api/reports/{name}/schema", "/api/reports/{name}/query", "/api/reports/{name}/lov", "/api/reports/{name}/default", "/api/reports/{name}/saved",
            "/api/download/{name}/{format}", "/api/reports/{name}/print/options", "/api/reports/{name}/print/preview", "/api/reports/{name}/print/submit",
            DocumentLinks.RouteFor(null), "/api/forms/{pageKey:guid}/{formKey:guid}/" })
        {
            Assert.NotEmpty(policies[route]);
            Assert.All(policies[route], policy => Assert.Equal("visitors", policy));
        }
        // Without its script a page shows no report and no message, and the backoffice is not open to visitors.
        foreach (var route in new[] { "/api/reports/ui/{file}", "/umbraco/reports/{name}/query", "/umbraco/report-download/{name}/{format}" })
        {
            Assert.NotEmpty(policies[route]);
            Assert.All(policies[route], Assert.Null);
        }
    }

    [Fact]
    public async Task An_export_is_logged_with_the_name_of_whoever_took_it()
    {
        var site = fixture.Site;
        var member = await site.CreateMemberAsync("export-reader");
        using var reader = await site.SignedIn("member", member.Id.ToString(), member.Username);
        using var administrator = await site.Administrator();
        var report = PublicSite.ReportName(PublicSite.ReportPage, PublicSite.PublicReport);
        string[] Exports() => fixture.Log.Entries.Where(entry => entry.Category == "AurorisNet.AppBlocks.ReportActivity").Select(entry => entry.Message.Replace("\"", "")).ToArray();
        var state = new { page = new { index = 1, size = 10 } };
        foreach (var (client, url, name) in new[] {
            (reader, "/api/download/" + report + "/csv", member.Username),
            (administrator, "/umbraco/report-download/configured/csv", PublicSite.AdminEmail),
        })
        {
            using var file = await client.PostAsJsonAsync(url, state);
            Assert.True(file.IsSuccessStatusCode, await file.Content.ReadAsStringAsync());
            Assert.EndsWith($" was exported as csv by {name}.", Exports()[^1]);
        }
        var before = Exports().Length;
        using var visitor = site.Anonymous();
        using var refused = await visitor.PostAsJsonAsync("/api/download/configured/csv", state);
        Assert.False(refused.IsSuccessStatusCode);
        Assert.Equal(before, Exports().Length);
    }

    [Fact]
    public async Task A_report_on_SQLite_searches_and_sorts_accented_text_as_a_reader_expects()
    {
        var site = fixture.Site;
        await using (var database = site.Service<ConnectionCatalog>().Openable(ConnectionCatalog.ApplicationConnection))
        {
            await database.OpenAsync();
            await using var insert = database.CreateCommand();
            insert.CommandText = "INSERT INTO PUBLIC_ROWS (id, title, owner) VALUES (101, 'Zoo', 'accents'), (102, 'École de vol', 'accents'), (103, 'école primaire', 'accents'), (104, 'Abri', 'accents'), (105, 'Cœur', 'accents')";
            await insert.ExecuteNonQueryAsync();
        }
        using var visitor = site.Anonymous();
        var report = PublicSite.ReportName(PublicSite.ReportPage, PublicSite.PublicReport);
        object[] composables = [new { kind = "filter", filters = new[] { new { expr = "owner = 'accents'" } } }, new { kind = "sort", sorts = new[] { new { col = "title", dir = "asc" } } }];
        async Task<string[]> Titles(string? search = null)
        {
            using var answer = await visitor.PostAsJsonAsync($"/api/reports/{report}/query", new {
                search, page = new { index = 1, size = 50 }, activeTable = "base", tables = new { @base = new { from = "definition", composables } } });
            var text = await answer.Content.ReadAsStringAsync();
            Assert.True(answer.IsSuccessStatusCode, text);
            return [.. JsonSerializer.Deserialize<JsonElement>(text).GetProperty("rows").EnumerateArray().Select(row => row.GetProperty("title").GetString()!)];
        }
        Assert.Equal(["Abri", "Cœur", "École de vol", "école primaire", "Zoo"], await Titles());
        foreach (var search in new[] { "ecole", "ÉCOLE" })
            Assert.Equal(["École de vol", "école primaire"], await Titles(search));
    }

    [Fact]
    public async Task A_reports_rows_keep_one_order_by_the_key_of_their_data_source()
        => await fixture.Site.WithServices(async services => {
            using var context = services.GetRequiredService<Umbraco.Cms.Core.Web.IUmbracoContextFactory>().EnsureUmbracoContext();
            var store = services.GetRequiredService<InteractiveReport.Core.Definitions.IReportDefinitionStore>();
            Assert.Equal(["id"], (await store.Find(PublicSite.PublishedRowsReport))!.KeyColumns);
        });

    [Fact]
    public async Task Report_blocks_read_tables_and_data_sources_apply_access_rules_persist_views_and_offer_printing()
    {
        var site = fixture.Site;
        using var admin = await site.Administrator();
        var tableReport = "/api/reports/" + PublicSite.ReportName(PublicSite.ReportPage, PublicSite.PublicReport);
        var sourceReport = "/api/reports/" + PublicSite.PublishedRowsReport;
        foreach (var report in new[] { tableReport, sourceReport })
        {
            var loaded = await admin.GetFromJsonAsync<JsonElement>(report + "/default");
            Assert.Contains("First public row", loaded.GetProperty("result").GetProperty("rows").GetRawText());
        }
        using var visitor = site.Anonymous();
        using var restricted = await visitor.GetAsync(sourceReport + "/default");
        Assert.False(restricted.IsSuccessStatusCode);
        using var saved = await admin.PostAsJsonAsync(tableReport + "/saved", new { title = "Composition view", state = new { page = new { index = 1, size = 10 } }, isGlobal = false });
        saved.EnsureSuccessStatusCode();
        var id = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        Assert.Contains("Composition view", await admin.GetStringAsync(tableReport + "/" + id));
        await using var database = site.Service<ConnectionCatalog>().Openable(ConnectionCatalog.ApplicationConnection);
        await database.OpenAsync();
        await using var command = database.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM IR_SAVED_REPORTS WHERE TITLE = 'Composition view'";
        Assert.Equal(1L, await command.ExecuteScalarAsync());
        var print = await admin.GetFromJsonAsync<JsonElement>(tableReport + "/print/options");
        Assert.True(print.TryGetProperty("paperSizes", out _));
    }

    [Fact]
    public async Task The_Forms_container_keeps_each_installed_plugin_block_and_its_placement_after_a_direct_update()
    {
        await fixture.Site.WithServices(async services =>
        {
            var key = BlockDefinitionKeys.FormsContainerGridKey;
            var dataTypes = services.GetRequiredService<IDataTypeService>();
            var grid = await dataTypes.GetAsync(key);
            Assert.NotNull(grid);
            var editor = services.GetRequiredService<DataEditorCollection>().Single(editor => editor.Alias == "Umbraco.BlockGrid");
            var serializer = services.GetRequiredService<IConfigurationEditorJsonSerializer>();
            Assert.Contains(BlockDefinitionKeys.Key("appSchedule").ToString(), editor.GetConfigurationEditor().ToDatabase(grid.ConfigurationData, serializer));
            grid.Name = "Edited forms container";
            Assert.True((await dataTypes.UpdateAsync(grid, Umbraco.Cms.Core.Constants.Security.SuperUserKey)).Success);
            var change = await services.GetRequiredService<SchemaInstaller>().UpdateAsync(default);
            Assert.True(change.Updated >= 1);
            Assert.Equal(0, (await services.GetRequiredService<SchemaInstaller>().UpdateAsync(default)).Updated);
            grid = await dataTypes.GetAsync(key);
            Assert.NotNull(grid);
            var configuration = JsonNode.Parse(editor.GetConfigurationEditor().ToDatabase(grid.ConfigurationData, serializer))!;
            var offered = configuration["blocks"]!.AsArray().Select(block => Guid.Parse(block!["contentElementTypeKey"]!.ToString())).ToHashSet();
            foreach (var alias in new[] { "appAttachments", "appSchedule", "appUmbracoAccountPicker", "appAntiSpam", "appReport" })
                Assert.Contains(BlockDefinitionKeys.Key(alias), offered);
            var honeypot = configuration["blocks"]!.AsArray().Single(block => block!["contentElementTypeKey"]!.ToString() == BlockDefinitionKeys.Key("appAntiSpam").ToString())!;
            Assert.False(honeypot["allowAtRoot"]!.GetValue<bool>());
            Assert.False(honeypot["allowInAreas"]!.GetValue<bool>());
            // A report, or a download-only report's button, may sit beside others, as other content blocks may.
            var report = configuration["blocks"]!.AsArray().Single(block => block!["contentElementTypeKey"]!.ToString() == BlockDefinitionKeys.Key("appReport").ToString())!;
            Assert.Equal([12, 8, 6, 4], report["columnSpanOptions"]!.AsArray().Select(option => option!["columnSpan"]!.GetValue<int>()));
            var region = configuration["blocks"]!.AsArray().Single(block => block!["contentElementTypeKey"]!.GetValue<string>() == BlockDefinitionKeys.Key(BlockDefinitionKeys.FormRegionAlias).ToString());
            Assert.Contains(region!["areas"]![0]!["specifiedAllowance"]!.AsArray(), rule => rule!["groupKey"]?.GetValue<string>() == honeypot["groupKey"]!.GetValue<string>());
        });
    }
}
