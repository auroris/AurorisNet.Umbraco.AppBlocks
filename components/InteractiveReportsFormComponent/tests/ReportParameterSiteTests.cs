using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.InteractiveReportsFormComponent.Tests;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.InteractiveReports.Tests;

/// <summary>
/// Report parameters on a published page, through the report endpoints: a summary with the parameter bar and choices from a list of
/// values, a report and a CSV button that follow it, and what each request decides: the declarations, the choices, the site's zone,
/// the row limit of a CSV button, and no report where a source or a list fails.
/// </summary>
[Collection("Standalone Umbraco")]
public sealed class ReportParameterSiteTests(ReportParameterSiteTests.Site fixture) : IClassFixture<ReportParameterSiteTests.Site>
{
    private static readonly Guid Page = BlockDefinitionKeys.Key("parameters-site:page"), Summary = BlockDefinitionKeys.Key("parameters-site:summary"),
        Follower = BlockDefinitionKeys.Key("parameters-site:follower"), Csv = BlockDefinitionKeys.Key("parameters-site:csv"),
        Plain = BlockDefinitionKeys.Key("parameters-site:plain"), Many = BlockDefinitionKeys.Key("parameters-site:many"),
        Broken = BlockDefinitionKeys.Key("parameters-site:broken");
    private static string Name(Guid block) => PublicSite.ReportName(Page, block);

    private const string SummarySql = """
        SELECT ID, SERVICE, OPENED_AT FROM REPORT_CASES
        WHERE OPENED_AT >= :REPORT.periodStart AND OPENED_AT < :REPORT.periodEnd AND (:REPORT.service IS NULL OR SERVICE = :REPORT.service)
        """;

    [Fact]
    public async Task Each_request_gives_the_declarations_their_choices_the_site_zone_and_a_CSV_button_every_row()
    {
        var site = fixture.Value;
        using var visitor = site.Anonymous();
        var reports = new ReportsClient(visitor, "");
        var zones = site.Service<SiteTimeZoneStore>();
        await zones.SaveAsync("America/Edmonton");
        try
        {
            var summary = await Schema(reports, Summary);
            Assert.Equal(["period", "service"], summary.GetProperty("parameters").EnumerateArray().Select(p => p.GetProperty("name").GetString()));
            var service = summary.GetProperty("parameters")[1];
            // Trimmed, without the empty value or the repeated one, and a blank label takes the value.
            Assert.Equal(["A01", "B02"], service.GetProperty("choices").EnumerateArray().Select(c => c.GetProperty("value").GetString()));
            Assert.Equal(["Alpha", "B02"], service.GetProperty("choices").EnumerateArray().Select(c => c.GetProperty("label").GetString()));
            Assert.Equal("America/Edmonton", summary.GetProperty("timeZone").GetString());
            Assert.Equal(100_000, summary.GetProperty("limits").GetProperty("maxRows").GetInt32());

            // A CSV button inherits declarations while keeping the normal query limit for its schema.
            var follower = await Schema(reports, Follower);
            Assert.Equal(["period", "service"], follower.GetProperty("parameters").EnumerateArray().Select(p => p.GetProperty("name").GetString()));
            Assert.Equal(JsonValueKind.Null, follower.GetProperty("parameters")[1].GetProperty("choices").ValueKind);
            Assert.Equal(100_000, (await Schema(reports, Csv)).GetProperty("limits").GetProperty("maxRows").GetInt32());
            // A list over its Maximum rows leaves a text input; one that fails leaves no report.
            Assert.Equal(JsonValueKind.Null, (await Schema(reports, Many)).GetProperty("parameters")[0].GetProperty("choices").ValueKind);
            using (var broken = await reports.SchemaAsync(Name(Broken))) Assert.NotEqual(HttpStatusCode.OK, broken.StatusCode);
            // A report without parameters gets no zone.
            Assert.NotEqual("America/Edmonton", (await Schema(reports, Plain)).GetProperty("timeZone").GetString());
            // The setting applies at once, and without it the server's zone does.
            await zones.SaveAsync(null);
            Assert.NotEqual("America/Edmonton", (await Schema(reports, Summary)).GetProperty("timeZone").GetString());
        }
        finally { await zones.SaveAsync(null); }
    }

    [Fact]
    public async Task A_query_echoes_the_values_and_a_CSV_keeps_an_earlier_cutoff()
    {
        // The first fixture row is exactly midnight UTC on the first day of the period.
        var zones = fixture.Value.Service<SiteTimeZoneStore>();
        await zones.SaveAsync("UTC");
        try
        {
            using var visitor = fixture.Value.Anonymous();
            var reports = new ReportsClient(visitor, "");
            var document = new { parameters = new { period = new { from = "2026-11-01", to = "2026-11-30" }, service = " A01 " }, asOf = "2026-11-20T12:00:00Z" };
            using var query = await reports.QueryAsync(Name(Summary), document);
            var result = await Read(query);
            Assert.Equal(["1", "2"], result.GetProperty("rows").EnumerateArray().Select(row => Text(row.GetProperty("ID"))));
            var echoed = result.GetProperty("document");
            Assert.Equal("A01", echoed.GetProperty("parameters").GetProperty("service").GetString());
            Assert.Equal("2026-11-01", echoed.GetProperty("parameters").GetProperty("period").GetProperty("from").GetString());
            Assert.Equal("2026-11-20T12:00:00.000Z", echoed.GetProperty("asOf").GetString());

            // The CSV button posts the summary's parameters and cutoff, which its file keeps.
            using var file = await reports.DownloadAsync(Name(Csv), "csv", JsonSerializer.SerializeToElement(new { parameters = echoed.GetProperty("parameters"), asOf = echoed.GetProperty("asOf") }));
            var csv = await file.Content.ReadAsStringAsync();
            Assert.True(file.IsSuccessStatusCode, csv);
            Assert.Contains("2026-11-20 12:00:00", csv);
            Assert.Equal(3, csv.Trim().Split('\n').Length);
            // The file is named after the block's Heading and the period, not the block's internal report name.
            Assert.Equal("Cases-CSV-2026-11-01-2026-11-30.csv", file.Content.Headers.ContentDisposition!.FileNameStar);
        }
        finally { await zones.SaveAsync(null); }
    }

    [Fact]
    public async Task A_report_definition_node_declares_parameters_in_its_options_and_cannot_set_a_zone()
    {
        var site = fixture.Value;
        var member = await site.CreateMemberAsync("parameters-reader");
        using var reader = await site.SignedIn("member", member.Id.ToString(), member.Username);
        var zones = site.Service<SiteTimeZoneStore>();
        await zones.SaveAsync("America/Edmonton");
        try
        {
            var schema = await Read(await new ReportsClient(reader, "").SchemaAsync("parameters.node"));
            Assert.Equal(["service", "period"], schema.GetProperty("parameters").EnumerateArray().Select(p => p.GetProperty("name").GetString()));
            Assert.Equal("America/Edmonton", schema.GetProperty("timeZone").GetString());
        }
        finally { await zones.SaveAsync(null); }
        Assert.Contains("Report options cannot contain timeZone; the site's time zone applies.", fixture.RefusedNode);
        Assert.Contains("The report's SQL uses :REPORT.periodEnd, which none of its parameters binds.", fixture.UnboundNode);
    }

    [Fact]
    public async Task No_report_answers_for_a_follower_without_its_source_or_a_source_changed_to_name_a_value_nobody_binds()
    {
        var site = fixture.Value;
        using var visitor = site.Anonymous();
        var reports = new ReportsClient(visitor, "");
        Assert.Equal(HttpStatusCode.OK, (await reports.SchemaAsync(PublicSite.ReportName(fixture.Changes, fixture.ChangedCsv))).StatusCode);
        await site.WithServices(services => {
            var contents = services.GetRequiredService<IContentService>();
            // The data source the CSV button reads now names :REPORT.region, which the summary does not declare.
            var source = contents.GetById(fixture.ChangedSource)!;
            source.SetValue("source", "SELECT ID FROM REPORT_CASES WHERE OPENED_AT < :REPORT.periodEnd AND SERVICE = :REPORT.region");
            Assert.True(contents.Save(source).Success);
#pragma warning disable CS0618
            Assert.True(contents.Publish(source, ["*"]).Success);
#pragma warning restore CS0618
            return Task.CompletedTask;
        });
        Assert.NotEqual(HttpStatusCode.OK, (await reports.SchemaAsync(PublicSite.ReportName(fixture.Changes, fixture.ChangedCsv))).StatusCode);
        // Published past the checks, a follower whose source is not on the page answers nothing.
        Assert.NotEqual(HttpStatusCode.OK, (await reports.SchemaAsync(PublicSite.ReportName(fixture.Changes, fixture.Orphan))).StatusCode);
    }

    [Fact]
    public async Task The_backoffice_preview_builds_the_declarations_and_choices_as_a_request_does()
    {
        var site = fixture.Value;
        using var administrator = await site.Administrator();
        var selection = JsonSerializer.Serialize(new { kind = "sql", connection = ConnectionCatalog.ApplicationConnection, source = SummarySql });
        using var created = await new ReportsClient(administrator, "").PreviewAsync(selection, SummaryParameters());
        var name = (await Read(created)).GetProperty("name").GetString();
        var schema = await Read(await administrator.GetAsync("/umbraco/reports/" + name + "/schema"));
        Assert.Equal(["A01", "B02"], schema.GetProperty("parameters")[1].GetProperty("choices").EnumerateArray().Select(c => c.GetProperty("value").GetString()));
        // Without the declarations the SQL names values nobody binds.
        using var refused = await new ReportsClient(administrator, "").PreviewAsync(selection);
        Assert.Equal(422, (int)refused.StatusCode);
        Assert.Contains(":REPORT.periodStart", await refused.Content.ReadAsStringAsync());
    }

    private static async Task<JsonElement> Schema(ReportsClient reports, Guid block) => await Read(await reports.SchemaAsync(Name(block)));

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
            return JsonDocument.Parse(text).RootElement.Clone();
        }
    }

    private static string Text(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();

    private static string SummaryParameters(string list = "")
        => Parameters(("period", "Period", "Office dates", "thisMonth", true, ""), ("service", "Text", "Service", "", false, list.Length > 0 ? list : ListUdi("parameters.services")));

    private static string ListUdi(string alias) => "umb://document/" + BlockDefinitionKeys.Key("parameters-site:list:" + alias).ToString("N");

    private static string Parameters(params (string Name, string Type, string Label, string Default, bool Required, string List)[] parameters)
    {
        var value = new JsonObject { ["layout"] = new JsonObject { ["Umbraco.BlockList"] = new JsonArray() }, ["contentData"] = new JsonArray(), ["settingsData"] = new JsonArray(), ["expose"] = new JsonArray() };
        foreach (var (name, type, label, initial, required, list) in parameters)
        {
            var key = Guid.NewGuid().ToString();
            var item = new JsonObject { ["key"] = key, ["contentTypeKey"] = BlockDefinitionKeys.Key("appReportParameter").ToString(), ["values"] = new JsonArray() };
            BlockPages.SetValue(item, "name", name); BlockPages.SetValue(item, "type", type); BlockPages.SetValue(item, "label", label);
            if (initial.Length > 0) BlockPages.SetValue(item, "defaultValue", initial);
            if (required) BlockPages.SetValue(item, "required", "1");
            if (list.Length > 0) BlockPages.SetValue(item, "listOfValues", list);
            value["contentData"]!.AsArray().Add(item);
            value["expose"]!.AsArray().Add(new JsonObject { ["contentKey"] = key, ["culture"] = null, ["segment"] = null });
            value["layout"]!["Umbraco.BlockList"]!.AsArray().Add(new JsonObject { ["contentKey"] = key, ["settingsKey"] = null });
        }
        return value.ToJsonString();
    }

    public sealed class Site : IAsyncLifetime
    {
        internal PublicSite Value { get; private set; } = null!;
        internal Guid Changes { get; } = BlockDefinitionKeys.Key("parameters-site:changes");
        internal Guid ChangedCsv { get; } = BlockDefinitionKeys.Key("parameters-site:changed-csv");
        internal Guid Orphan { get; } = BlockDefinitionKeys.Key("parameters-site:orphan");
        internal Guid ChangedSource { get; private set; }
        internal string RefusedNode { get; private set; } = "";
        internal string UnboundNode { get; private set; } = "";

        public async ValueTask InitializeAsync()
        {
            Value = await PublicSite.StartAsync();
            await Value.WithServices(async services => {
                await using (var connection = services.GetRequiredService<ConnectionCatalog>().Openable(ConnectionCatalog.ApplicationConnection))
                {
                    await connection.OpenAsync();
                    await using var command = connection.CreateCommand();
                    command.CommandText = """
                        CREATE TABLE REPORT_CASES (ID INTEGER PRIMARY KEY, SERVICE TEXT NOT NULL, OPENED_AT TEXT NOT NULL);
                        INSERT INTO REPORT_CASES VALUES (1, 'A01', '2026-11-01 00:00:00'), (2, 'A01', '2026-11-15 08:30:00'), (3, 'B02', '2026-11-16 09:00:00'),
                            (4, 'A01', '2026-11-20 12:00:00'), (5, 'A01', '2026-10-31 23:59:59');
                        CREATE TABLE REPORT_SERVICES (CODE TEXT, LABEL TEXT);
                        INSERT INTO REPORT_SERVICES VALUES ('  A01 ', 'Alpha'), ('A01', 'Again'), ('', 'Empty'), ('B02', '');
                        CREATE TABLE REPORT_MANY (CODE TEXT);
                        INSERT INTO REPORT_MANY VALUES ('X'), ('Y'), ('Z');
                        CREATE TABLE REPORT_BROKEN (CODE TEXT);
                        INSERT INTO REPORT_BROKEN VALUES ('X');
                        """;
                    await command.ExecuteNonQueryAsync();
                }
                var contents = services.GetRequiredService<IContentService>();
#pragma warning disable CS0618
                IContent Publish(IContent node, bool succeeds = true)
                {
                    Assert.True(contents.Save(node).Success);
                    var published = contents.Publish(node, ["*"]);
                    var messages = string.Join("; ", published.EventMessages?.GetAll().Select(m => m.Message) ?? []);
                    Assert.True(published.Success == succeeds, node.Name + ": " + messages);
                    if (!succeeds) node.Name = messages;
                    return node;
                }
                var folder = Publish(contents.Create("Parameter sources", -1, "dataSources"));
                foreach (var (alias, sql, maximum) in new[] { ("parameters.services", "SELECT CODE, LABEL FROM REPORT_SERVICES", "200"),
                    ("parameters.many", "SELECT CODE, CODE AS LABEL FROM REPORT_MANY", "2"), ("parameters.broken", "SELECT CODE, CODE AS LABEL FROM REPORT_BROKEN", "200") })
                {
                    var list = contents.Create(alias, folder.Id, "listOfValues");
                    list.Key = BlockDefinitionKeys.Key("parameters-site:list:" + alias);
                    list.SetValue("alias", alias); list.SetValue("connection", ConnectionCatalog.ApplicationConnection); list.SetValue("sql", sql);
                    list.SetValue("displayColumn", "LABEL"); list.SetValue("valueColumn", "CODE"); list.SetValue("maximumRows", maximum); list.SetValue("access", "Public");
                    Publish(list);
                }
                IContent Source(string alias, string sql)
                {
                    var source = contents.Create(alias, folder.Id, "sqlDataSource");
                    source.SetValue("alias", alias); source.SetValue("connection", ConnectionCatalog.ApplicationConnection);
                    source.SetValue("source", sql); source.SetValue("access", "Public");
                    return Publish(source);
                }
                const string CsvSql = "SELECT ID, SERVICE, :REPORT.asOf AS EXPORT_AS_OF_UTC FROM REPORT_CASES WHERE OPENED_AT >= :REPORT.periodStart AND OPENED_AT < :REPORT.periodEnd AND (:REPORT.service IS NULL OR SERVICE = :REPORT.service)";
                var cases = Source("parameters.cases", CsvSql);
                var changed = Source("parameters.changed", "SELECT ID FROM REPORT_CASES WHERE OPENED_AT < :REPORT.periodEnd");
                ChangedSource = changed.Key;

                static string Sql(string sql) => JsonSerializer.Serialize(new { kind = "sql", connection = ConnectionCatalog.ApplicationConnection, source = sql });
                static string Published(IContent source) => JsonSerializer.Serialize(new { kind = "dataSource", source = AppBlockValues.Udi(source.Key) });
                var body = Set();
                // The follower comes first in the document, as a page may place it.
                Add(body, Follower, ("heading", "Cases by service"), ("dataSource", Sql("SELECT ID FROM REPORT_CASES WHERE OPENED_AT < :REPORT.periodEnd AND (:REPORT.service IS NULL OR SERVICE = :REPORT.service)")),
                    ("parameterSource", Summary.ToString()));
                Add(body, Summary, ("heading", "Summary"), ("dataSource", Sql(SummarySql)), ("parameters", SummaryParameters()));
                Add(body, Csv, ("heading", "Cases CSV"), ("dataSource", Published(cases)), ("parameterSource", Summary.ToString()), ("downloadOnly", "1"));
                Add(body, Plain, ("heading", "Plain"), ("dataSource", Sql("SELECT ID FROM REPORT_CASES")));
                Add(body, Many, ("heading", "Many"), ("dataSource", Sql("SELECT ID FROM REPORT_CASES WHERE :REPORT.code IS NULL OR SERVICE = :REPORT.code")),
                    ("parameters", Parameters(("code", "Text", "Code", "", false, ListUdi("parameters.many")))));
                Add(body, Broken, ("heading", "Broken"), ("dataSource", Sql("SELECT ID FROM REPORT_CASES WHERE :REPORT.code IS NULL OR SERVICE = :REPORT.code")),
                    ("parameters", Parameters(("code", "Text", "Code", "", false, ListUdi("parameters.broken")))));
                var page = contents.Create("Parameters", contents.GetRootContent().First().Id, "publicPage");
                page.Key = Page;
                page.SetValue("content", body.ToJsonString());
                Publish(page);

                // A page for the changes one test makes: a CSV button over a data source it changes, and, published past the checks, a
                // follower whose source is not on the page.
                var changes = Set();
                var source = Guid.NewGuid();
                Add(changes, source, ("heading", "Summary"), ("dataSource", Sql(SummarySql)), ("parameters", SummaryParameters()));
                Add(changes, ChangedCsv, ("heading", "Changed CSV"), ("dataSource", Published(changed)), ("parameterSource", source.ToString()), ("downloadOnly", "1"));
                Add(changes, Orphan, ("heading", "Orphan"), ("dataSource", Sql("SELECT ID FROM REPORT_CASES WHERE OPENED_AT < :REPORT.periodEnd")), ("parameterSource", Guid.NewGuid().ToString()));
                var other = contents.Create("Parameter changes", contents.GetRootContent().First().Id, "publicPage");
                other.Key = Changes;
                other.SetValue("content", changes.ToJsonString());
                using (var scope = services.GetRequiredService<Umbraco.Cms.Core.Scoping.ICoreScopeProvider>().CreateCoreScope())
                {
                    using (scope.Notifications.Suppress())
                    {
                        Assert.True(contents.Save(other).Success);
                        Assert.True(contents.Publish(other, ["*"]).Success);
                    }
                    scope.Complete();
                }
                Umbraco.Extensions.DistributedCacheExtensions.RefreshContentCache(services.GetRequiredService<Umbraco.Cms.Core.Cache.DistributedCache>(),
                    [new Umbraco.Cms.Core.Services.Changes.TreeChange<IContent>(contents.GetById(Changes)!, Umbraco.Cms.Core.Services.Changes.TreeChangeTypes.RefreshNode)]);

                // Report definition nodes: parameters in the options; a zone or an unbound name is refused.
                IContent Node(string alias, string options, bool succeeds)
                {
                    var node = contents.Create(alias, folder.Id, "reportDefinition");
                    node.SetValue("alias", alias); node.SetValue("dataSource", AppBlockValues.Udi(cases.Key)); node.SetValue("options", options);
                    return Publish(node, succeeds);
                }
                const string Declared = """{"parameters":{"period":{"type":"period","label":"Office dates","default":"thisMonth"}}}""";
                Node("parameters.node", Declared.Replace("\"period\":{", "\"service\":{\"type\":\"text\",\"label\":\"Service\"},\"period\":{"), true);
                RefusedNode = Node("parameters.zoned", Declared.Replace("{\"parameters\"", "{\"timeZone\":\"UTC\",\"parameters\""), false).Name!;
                UnboundNode = Node("parameters.unbound", """{"parameters":{"service":{"type":"text","label":"Service"}}}""", false).Name!;
#pragma warning restore CS0618
                // The list a report reads fails from now on.
                await using (var connection = services.GetRequiredService<ConnectionCatalog>().Openable(ConnectionCatalog.ApplicationConnection))
                {
                    await connection.OpenAsync();
                    await using var drop = connection.CreateCommand();
                    drop.CommandText = "DROP TABLE REPORT_BROKEN";
                    await drop.ExecuteNonQueryAsync();
                }
            });
        }

        public ValueTask DisposeAsync() => Value.DisposeAsync();

        private static JsonObject Set() => new() { ["layout"] = new JsonObject { ["Umbraco.BlockList"] = new JsonArray() }, ["contentData"] = new JsonArray(), ["settingsData"] = new JsonArray(), ["expose"] = new JsonArray() };

        private static void Add(JsonObject set, Guid key, params (string Alias, string Value)[] values)
        {
            set["contentData"]!.AsArray().Add(new JsonObject { ["key"] = key.ToString(), ["contentTypeKey"] = BlockDefinitionKeys.Key("appReport").ToString(),
                ["values"] = new JsonArray(values.Select(v => (JsonNode)new JsonObject { ["alias"] = v.Alias, ["value"] = v.Value, ["culture"] = null, ["segment"] = null }).ToArray()) });
            set["expose"]!.AsArray().Add(new JsonObject { ["contentKey"] = key.ToString(), ["culture"] = null, ["segment"] = null });
            set["layout"]!["Umbraco.BlockList"]!.AsArray().Add(new JsonObject { ["contentKey"] = key.ToString(), ["settingsKey"] = null });
        }
    }
}
