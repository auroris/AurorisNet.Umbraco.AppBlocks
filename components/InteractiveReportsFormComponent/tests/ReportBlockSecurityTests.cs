using System.Net;
using System.Text.Json.Nodes;
using AurorisNet.AppBlocks.Tests;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.InteractiveReports.Setup;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.InteractiveReports.Tests;

/// <summary>
/// A report block's endpoints answer only those its page would render it for: the block's own Security condition, and that of a
/// container enclosing it, decide for each caller, as the rendered page does. The report's definition and its authorization are
/// both resolved through the block's published path, so the schema, the rows, the download and printing all refuse alike.
/// </summary>
[Collection("Standalone Umbraco")]
public sealed class ReportBlockSecurityTests
{
    private const string SignedInOnly = "User is signed in";

    [Fact]
    public async Task A_report_block_that_Security_omits_answers_none_of_its_endpoints_to_that_caller()
    {
        await using var site = await PublicSite.StartAsync();
        var member = await site.CreateMemberAsync("security-reader");
        using var reader = await site.SignedIn("member", member.Id.ToString(), member.Username);
        using var visitor = site.Anonymous();
        var own = PublicSite.LinkReport("create", "Public");
        var enclosed = PublicSite.LinkReport("open", "Public");

        // Before: the page is open, and both reports answer anyone it admits.
        foreach (var client in new[] { visitor, reader })
            foreach (var report in new[] { own, enclosed })
                Assert.Equal(HttpStatusCode.OK, await Status(client, report, "/schema"));

        // One block gets its own Security condition; the other moves into a Forms container whose Security condition admits the same.
        await ChangeLinksPage(site, value => {
            AddSecurity(Content(value, own), SignedInOnly);
            Enclose(value, enclosed, SignedInOnly);
        });

        foreach (var report in new[] { own, enclosed })
        {
            // Someone signed in still reads the report.
            Assert.Equal(HttpStatusCode.OK, await Status(reader, report, "/schema"));
            Assert.Equal(HttpStatusCode.OK, await Status(reader, report, "/default"));
            // Someone the page admits, but whom the condition omits, reaches neither its definition nor its rows, whatever they ask for.
            foreach (var endpoint in new[] { "/schema", "/default" })
            {
                var status = await Status(visitor, report, endpoint);
                Assert.True((int)status is >= 400 and < 500, $"{report}{endpoint}: {status}");
            }
        }
    }

    /// <summary>An editor's starting view that does not read as one, as text typed by hand can be, leaves the report on its default view.</summary>
    [Fact]
    public async Task A_starting_view_that_does_not_read_leaves_the_report_on_its_default_view()
    {
        await using var site = await PublicSite.StartAsync();
        var report = PublicSite.LinkReport("create", "Public");
        await ChangeLinksPage(site, value => {
            var values = Content(value, report)["values"]!.AsArray();
            foreach (var old in values.Where(v => v!["alias"]!.GetValue<string>() == "initialState").ToArray()) values.Remove(old);
            values.Add(new JsonObject { ["alias"] = "initialState", ["value"] = "{\"page\": not a view", ["culture"] = null, ["segment"] = null });
        });
        using var visitor = site.Anonymous();
        Assert.Equal(HttpStatusCode.OK, await Status(visitor, report, "/schema"));
        Assert.Equal(HttpStatusCode.OK, await Status(visitor, report, "/default"));
    }

    /// <summary>Changes the Links page's blocks and publishes them past the publish checks, which these tests are not about: without notifications, then the cache refreshed by hand.</summary>
    private static Task ChangeLinksPage(PublicSite site, Action<JsonObject> change) => site.WithServices(services => {
        var contents = services.GetRequiredService<IContentService>();
        var page = contents.GetById(PublicSite.LinksPage)!;
        var value = JsonNode.Parse((string)page.GetValue("content")!)!.AsObject();
        change(value);
        page.SetValue("content", value.ToJsonString());
        using (var scope = services.GetRequiredService<Umbraco.Cms.Core.Scoping.ICoreScopeProvider>().CreateCoreScope())
        {
            using (scope.Notifications.Suppress())
            {
                Assert.True(contents.Save(page).Success);
#pragma warning disable CS0618
                Assert.True(contents.Publish(page, ["*"]).Success);
#pragma warning restore CS0618
            }
            scope.Complete();
        }
        Umbraco.Extensions.DistributedCacheExtensions.RefreshContentCache(services.GetRequiredService<Umbraco.Cms.Core.Cache.DistributedCache>(),
            [new Umbraco.Cms.Core.Services.Changes.TreeChange<IContent>(contents.GetById(PublicSite.LinksPage)!, Umbraco.Cms.Core.Services.Changes.TreeChangeTypes.RefreshNode)]);
        return Task.CompletedTask;
    });

    private static async Task<HttpStatusCode> Status(HttpClient client, Guid report, string endpoint)
    {
        using var response = await client.GetAsync("/api/reports/" + PublicSite.ReportName(PublicSite.LinksPage, report) + endpoint);
        return response.StatusCode;
    }

    private static JsonObject Content(JsonObject value, Guid key)
        => value["contentData"]!.AsArray().Single(item => Guid.Parse(item!["key"]!.GetValue<string>()) == key)!.AsObject();

    /// <summary>Gives a block a Security condition of one rule with this comparison.</summary>
    private static void AddSecurity(JsonObject block, string comparison)
    {
        var condition = Guid.NewGuid().ToString();
        var rule = new JsonObject {
            ["key"] = condition, ["contentTypeKey"] = BlockDefinitionKeys.Key("appSecurityCondition").ToString(),
            ["values"] = new JsonArray(new JsonObject { ["alias"] = "comparison", ["value"] = comparison, ["culture"] = null, ["segment"] = null }),
        };
        block["values"]!.AsArray().Add(new JsonObject {
            ["alias"] = BlockConditions.Security, ["culture"] = null, ["segment"] = null,
            ["value"] = new JsonObject {
                ["layout"] = new JsonObject { ["Umbraco.BlockList"] = new JsonArray(new JsonObject { ["contentKey"] = condition, ["settingsKey"] = null }) },
                ["contentData"] = new JsonArray(rule),
                ["settingsData"] = new JsonArray(),
                ["expose"] = new JsonArray(new JsonObject { ["contentKey"] = condition, ["culture"] = null, ["segment"] = null }),
            },
        });
    }

    /// <summary>Moves a top-level block of the page's block list into a new Forms container, which gets the Security condition.</summary>
    private static void Enclose(JsonObject value, Guid key, string comparison)
    {
        var text = key.ToString();
        var block = Content(value, key);
        value["contentData"]!.AsArray().Remove(block);
        var expose = value["expose"]!.AsArray();
        foreach (var entry in expose.Where(e => e!["contentKey"]!.GetValue<string>() == text).ToArray()) expose.Remove(entry);
        var layout = value["layout"]!["Umbraco.BlockList"]!.AsArray();
        foreach (var entry in layout.Where(e => e!["contentKey"]!.GetValue<string>() == text).ToArray()) layout.Remove(entry);

        var grid = new JsonObject {
            ["layout"] = new JsonObject { ["Umbraco.BlockGrid"] = new JsonArray(new JsonObject {
                ["contentKey"] = text, ["settingsKey"] = null, ["columnSpan"] = 12, ["rowSpan"] = 1, ["areas"] = new JsonArray() }) },
            ["contentData"] = new JsonArray(block),
            ["settingsData"] = new JsonArray(),
            ["expose"] = new JsonArray(new JsonObject { ["contentKey"] = text, ["culture"] = null, ["segment"] = null }),
        };
        var containerKey = Guid.NewGuid().ToString();
        var container = new JsonObject {
            ["key"] = containerKey, ["contentTypeKey"] = BlockDefinitionKeys.Key(BlockDefinitionKeys.FormsContainerAlias).ToString(),
            ["values"] = new JsonArray(new JsonObject { ["alias"] = "forms", ["value"] = grid.ToJsonString(), ["culture"] = null, ["segment"] = null }),
        };
        AddSecurity(container, comparison);
        value["contentData"]!.AsArray().Add(container);
        expose.Add(new JsonObject { ["contentKey"] = containerKey, ["culture"] = null, ["segment"] = null });
        layout.Add(new JsonObject { ["contentKey"] = containerKey, ["settingsKey"] = null, ["columnSpan"] = 12, ["rowSpan"] = 1, ["areas"] = new JsonArray() });
    }
}
