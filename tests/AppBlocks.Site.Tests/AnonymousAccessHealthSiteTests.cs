using System.Net;
using AurorisNet.AppBlocks.Api;
using AurorisNet.AppBlocks.Databases;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core.HealthChecks;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>
/// The Anonymous access line of the Health Check screen on the public site: what someone with no account reaches, as the engine
/// decides it, with Public Access, Security conditions, data source access and the classes that decide for themselves.
/// </summary>
[Collection("Standalone Umbraco")]
[Trait("Category", "Site")]
public sealed class AnonymousAccessHealthSiteTests
{
    [Fact]
    public async Task The_health_check_lists_what_anyone_reaches_and_follows_a_change_of_access()
    {
        await using var site = await PublicSite.StartAsync();
        await site.WithServices(services => {
            var contents = services.GetRequiredService<IContentService>();
#pragma warning disable CS0618
            var root = contents.Create("API", -1, ApiEndpointCatalog.RootAlias);
            Assert.True(contents.Save(root).Success);
            Assert.True(contents.Publish(root, ["*"]).Success);
            foreach (var (alias, access) in new[] { ("public-rows", "Public"), ("member-rows", "Not public") })
            {
                var endpoint = contents.Create(alias, root.Id, ApiEndpointCatalog.Alias);
                endpoint.SetValue("alias", alias); endpoint.SetValue("route", alias);
                endpoint.SetValue("sql", "SELECT id, title FROM PUBLIC_ROWS"); endpoint.SetValue("access", access);
                Assert.True(contents.Save(endpoint).Success);
                var published = contents.Publish(endpoint, ["*"]);
                Assert.True(published.Success, alias + ": " + string.Join("; ", published.EventMessages?.GetAll().Select(m => m.Message) ?? []));
            }
#pragma warning restore CS0618
            return Task.CompletedTask;
        });

        var lines = await ReportAsync(site);
        var report = string.Join("\n", lines.Select(line => line.Message));
        Assert.StartsWith("Checked ", lines[0].Message);
        Assert.Equal(StatusResultType.Info, lines[0].Type);
        // Nothing here is open to writes or left unchecked, so every line is information.
        Assert.All(lines, line => Assert.Equal(StatusResultType.Info, line.Type));
        // Classes decide for themselves: listed to verify, never as safe or unsafe, and Anti-spam is installed on this site.
        Assert.Contains("Verify authorization in code", Line(lines, "Verify authorization in code").Message);
        Assert.Contains("page \"Home / Contact\"", report);
        Assert.Contains("uses the form class public.contact, without an Anti-spam block", report);
        Assert.Contains("uses the form class public.refuses", report);
        Assert.Contains("open forms without an Anti-spam block", report);
        Assert.Contains("belongs to records of the form class public.open, which decides in code who reads and changes the files", report);
        // A Public source with write groups reads for anyone and writes for no one anonymous.
        Assert.Contains("form \"Form\" reads the data source \"Writers\" (public.writers)", report);
        Assert.DoesNotContain("writes to the data source \"Writers\"", report);
        // A report over a table follows the page; one whose SQL binds the caller does not reach anyone anonymous.
        Assert.Contains("lets anyone view, query and export its own table PUBLIC_ROWS", report);
        Assert.DoesNotContain("its own SQL query", report);
        // Public Access, inherited, and a Security condition both keep a block out; so does a source that is not Public.
        Assert.DoesNotContain("Home / Members / Inside", report);
        Assert.DoesNotContain("Home / Staff only", report);
        Assert.DoesNotContain("public.engine", report);
        // Endpoints have no page: Public answers anyone, Not public does not.
        Assert.Contains("/api/data/public-rows: endpoint \"public-rows\" reads its own SQL", Line(lines, "These API endpoints answer anyone").Message);
        Assert.DoesNotContain("member-rows", report);
        Assert.Contains("registered in code and may refuse some of these", report);

        // The engine's own source opened to anonymous writes: a warning, unless Read Only always locks it.
        site.Switch.PublicEngine = site.Switch.AnonymousEngineWrites = true;
        try
        {
            lines = await ReportAsync(site);
            report = string.Join("\n", lines.Select(line => line.Message));
            var open = Assert.Single(lines, line => line.Type == StatusResultType.Warning);
            Assert.StartsWith("Anyone can write with no member group", open.Message);
            var warning = open.Message;
            Assert.Contains("page \"Home / Engine\"", warning);
            Assert.Contains("writes to the data source \"Rows\" (public.engine), without an Anti-spam block", warning);
            Assert.Contains("page \"Home / Read only review\"", warning);
            Assert.Contains("a Read Only condition depends on the record", warning);
            Assert.DoesNotContain("Home / Archive", warning);
            Assert.DoesNotContain("Home / Staff only", report);
            Assert.Contains("page \"Home / Archive\"", report);
            Assert.Contains("shows rows of the data source \"Rows\" (public.engine), which anyone can write, for the records the form class public.closed loads", report);
        }
        finally { site.Switch.PublicEngine = site.Switch.AnonymousEngineWrites = false; }
    }

    private sealed record ReportLine(StatusResultType Type, string Message);

    private static ReportLine Line(IEnumerable<ReportLine> lines, string start)
        => Assert.Single(lines, line => line.Message.StartsWith(start, StringComparison.Ordinal));

    /// <summary>The check's Anonymous access statuses, each without its label, in order.</summary>
    private static async Task<IReadOnlyList<ReportLine>> ReportAsync(PublicSite site)
    {
        const string label = "Anonymous access: ";
        var lines = new List<ReportLine>();
        await site.WithServices(async services => {
            var check = Assert.Single(services.GetRequiredService<HealthCheckCollection>().OfType<AppBlocksHealthCheck>());
            foreach (var status in await check.GetStatusAsync())
                if (WebUtility.HtmlDecode(status.Message) is { } message && message.StartsWith(label, StringComparison.Ordinal))
                    lines.Add(new(status.ResultType, message[label.Length..]));
        });
        Assert.NotEmpty(lines);
        // Information and warnings, never an error: a public contact form is a normal thing to have.
        Assert.DoesNotContain(lines, line => line.Type == StatusResultType.Error);
        return lines;
    }
}
