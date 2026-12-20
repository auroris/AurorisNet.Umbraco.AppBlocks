using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AurorisNet.AppBlocks.Tests;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.InteractiveReports.DataSources;
using AurorisNet.AppBlocks.Setup;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.InteractiveReports.Tests;

/// <summary>A saved view shows its report's rows, so reading, changing or deleting one asks whether the caller may read the report now.</summary>
[Collection("Standalone Umbraco")]
public sealed class SavedViewAccessSiteTests
{
    private const string Report = "writers-only-rows";

    [Fact]
    public async Task Saved_views_of_a_specific_groups_report_follow_who_may_read_the_report()
    {
        await using var site = await PublicSite.StartAsync();
        var reportKey = Guid.NewGuid();
        await site.WithServices(async services => {
            var writers = (await services.GetRequiredService<IMemberGroupService>().GetAllAsync()).Single(g => g.Name == PublicSite.WritersGroup);
            var contents = services.GetRequiredService<IContentService>();
            var root = contents.GetRootContent().Single(c => c.ContentType.Alias == "dataSources");
            var spec = new ReportDefinitionSpec(Report, "Writers' rows", ReportAccess.SpecificGroups) {
                AccessGroups = [writers.Key], Controls = ["search", "sort", "savedReports"], MaxRows = 0, DefaultPageSize = 10, MaxPageSize = 50,
            };
            var installer = services.GetRequiredService<OwnedNodeInstaller>();
            installer.Install(OwnedReports.FromSql(reportKey, Report, root.Key, spec, ConnectionCatalog.ApplicationConnection, "SELECT id, title FROM PUBLIC_ROWS"));
            var source = contents.GetPagedChildren(root.Id, 0, 50, out _, propertyAliases: [], filter: null, ordering: null, loadTemplates: false)
                .Single(c => c.Name == "public.schedule.rows");
            var sourceReport = OwnedReports.FromDataSource(Guid.NewGuid(), "Schedule", root.Key,
                new ReportDefinitionSpec("schedule-for-members", "Schedule", ReportAccess.SignedInAccounts), source.Key);
            installer.Install(sourceReport);
        });
        await site.WithServices(async services => {
            var catalog = services.GetRequiredService<PublishedReportCatalog>();
            await catalog.LoadAsync();
            var report = Assert.IsType<PublishedReport>(catalog.FindReportByKey(reportKey));
            Assert.Equal("Writers' rows", report.Definition.Title);
            Assert.Equal(["search", "sort", "savedReports"], report.Definition.Features);
            Assert.Equal((0, 10, 50), (report.Definition.MaxRows, report.Definition.DefaultPageSize, report.Definition.MaxPageSize));
            var schedule = catalog.ReportNodes["schedule-for-members"];
            Assert.Equal("public.schedule.rows", schedule.DataSource!.Alias);
            Assert.Null(schedule.MemberGroups);
        });
        var writer = await Member(site, "writer", PublicSite.WritersGroup);
        var reviewer = await Member(site, "reviewer", PublicSite.ReviewersGroup);
        using var writing = await site.SignedIn("member", writer.Id.ToString(), writer.Username);
        using var reviewing = await site.SignedIn("member", reviewer.Id.ToString(), reviewer.Username);
        using var admin = await site.Administrator();

        var own = await Save(writing, "/api/reports", "Writer's view", isGlobal: false);
        var shared = await Save(admin, "/umbraco/reports", "Everyone's view", isGlobal: true);
        foreach (var id in new[] { own, shared })
            Assert.Equal(HttpStatusCode.OK, (await writing.GetAsync($"/api/reports/{Report}/{id}")).StatusCode);
        // Someone outside the report's groups reads none of its views, the shared one included.
        Assert.False((await reviewing.GetAsync($"/api/reports/{Report}/{shared}")).IsSuccessStatusCode);
        // Another reader of the report opens the shared view, and neither opens nor removes a view that is someone else's.
        var colleague = await Member(site, "colleague", PublicSite.WritersGroup);
        using (var browsing = await site.SignedIn("member", colleague.Id.ToString(), colleague.Username))
        {
            Assert.Equal(HttpStatusCode.OK, (await browsing.GetAsync($"/api/reports/{Report}/schema")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await browsing.GetAsync($"/api/reports/{Report}/{shared}")).StatusCode);
            Assert.False((await browsing.GetAsync($"/api/reports/{Report}/{own}")).IsSuccessStatusCode);
            Assert.False((await browsing.DeleteAsync($"/api/reports/{own}")).IsSuccessStatusCode);
            Assert.False((await browsing.DeleteAsync($"/api/reports/{shared}")).IsSuccessStatusCode);
        }
        foreach (var id in new[] { own, shared })
            Assert.Equal(HttpStatusCode.OK, (await writing.GetAsync($"/api/reports/{Report}/{id}")).StatusCode);

        // A writer removed from the group keeps no way back in through the views they saved.
        await site.WithServices(services => {
#pragma warning disable CS0618
            services.GetRequiredService<IMemberService>().DissociateRole(writer.Id, PublicSite.WritersGroup);
#pragma warning restore CS0618
            return Task.CompletedTask;
        });
        Assert.False((await writing.GetAsync($"/api/reports/{Report}/schema")).IsSuccessStatusCode);
        foreach (var id in new[] { own, shared })
            Assert.False((await writing.GetAsync($"/api/reports/{Report}/{id}")).IsSuccessStatusCode);
        Assert.False((await writing.DeleteAsync($"/api/reports/{own}")).IsSuccessStatusCode);
        // An administrator still reads and removes them.
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/umbraco/reports/{Report}/{own}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/umbraco/reports/{own}")).StatusCode);
    }

    [Fact]
    public async Task Schedule_report_sources_enforce_report_definition_access_and_refuse_anonymous_readers()
    {
        await using var site = await PublicSite.StartAsync();
        await site.WithServices(async services => {
            var writers = (await services.GetRequiredService<IMemberGroupService>().GetAllAsync()).Single(g => g.Name == PublicSite.WritersGroup);
            var contents = services.GetRequiredService<IContentService>();
            var root = contents.GetRootContent().Single(c => c.ContentType.Alias == "dataSources");
#pragma warning disable CS0618
            var openRows = contents.Create("open.schedule.rows", root.Id, "sqlDataSource");
            openRows.SetValue("alias", "open.schedule.rows");
            openRows.SetValue("connection", ConnectionCatalog.ApplicationConnection);
            openRows.SetValue("source", "SCHEDULE_ROWS");
            openRows.SetValue("keyColumns", "key");
            openRows.SetValue("access", "Public");
            Assert.True(contents.Save(openRows).Success);
            Assert.True(contents.Publish(openRows, ["*"]).Success);
#pragma warning restore CS0618
            var installer = services.GetRequiredService<OwnedNodeInstaller>();
            installer.Install(OwnedReports.FromDataSource(Guid.NewGuid(), "Writers schedule", root.Key,
                new ReportDefinitionSpec("writers-schedule", "Writers schedule", ReportAccess.SpecificGroups) { AccessGroups = [writers.Key] },
                openRows.Key));
            installer.Install(OwnedReports.FromDataSource(Guid.NewGuid(), "Admins schedule", root.Key,
                new ReportDefinitionSpec("admins-schedule", "Admins schedule", ReportAccess.Administrators),
                openRows.Key));
        });

        var writer = await Member(site, "sched-writer", PublicSite.WritersGroup);
        var reviewer = await Member(site, "sched-reviewer", PublicSite.ReviewersGroup);
        var writerPrincipal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new(System.Security.Claims.ClaimTypes.NameIdentifier, writer.Id.ToString()),
             new(AurorisNet.AppBlocks.Authentication.ApplicationAccessPolicy.AccountKeyClaim, writer.Key.ToString("D"))],
            Microsoft.AspNetCore.Identity.IdentityConstants.ApplicationScheme));
        var reviewerPrincipal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new(System.Security.Claims.ClaimTypes.NameIdentifier, reviewer.Id.ToString()),
             new(AurorisNet.AppBlocks.Authentication.ApplicationAccessPolicy.AccountKeyClaim, reviewer.Key.ToString("D"))],
            Microsoft.AspNetCore.Identity.IdentityConstants.ApplicationScheme));

        await site.WithServices(async services => {
            var provider = Assert.Single(services.GetServices<AurorisNet.AppBlocks.Schedules.IScheduleSourceProvider>().OfType<ReportScheduleSources>());
            await provider.LoadAsync();
            Assert.True(provider.TryResolve("writers-schedule", out var writersSource) && writersSource is { FromReport: true });
            // Underlying SQL data source is Public, yet the report definition denies anonymous and out-of-group readers.
            Assert.Equal(AurorisNet.AppBlocks.DataSources.DataSourceAccess.Public, writersSource!.Definition.Access);
            Assert.False(provider.AllowsAnonymousRead(writersSource));
            Assert.False(await provider.AuthorizeAsync(writersSource, AurorisNet.AppBlocks.Blocks.AppPageAccess.Anonymous));
            Assert.False(await provider.AuthorizeAsync(writersSource, reviewerPrincipal));
            Assert.True(await provider.AuthorizeAsync(writersSource, writerPrincipal));

            Assert.True(provider.TryResolve("admins-schedule", out var adminsSource) && adminsSource is { FromReport: true });
            Assert.False(provider.AllowsAnonymousRead(adminsSource!));
            Assert.False(await provider.AuthorizeAsync(adminsSource!, writerPrincipal));
            var superUser = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
                [new(System.Security.Claims.ClaimTypes.NameIdentifier, Umbraco.Cms.Core.Constants.Security.SuperUserKey.ToString("D"))],
                Umbraco.Cms.Core.Constants.Security.BackOfficeAuthenticationType));
            Assert.True(await provider.AuthorizeAsync(adminsSource!, superUser));
        });
    }

    private static async Task<IMember> Member(PublicSite site, string name, string group)
    {
        IMember? created = null;
        await site.WithServices(services => {
            var members = services.GetRequiredService<IMemberService>();
            var username = name + "-" + Guid.NewGuid().ToString("N")[..8];
            created = members.CreateMemberWithIdentity(username, username + "@example.invalid", username, "Member", isApproved: true);
            members.Save(created);
#pragma warning disable CS0618
            members.AssignRole(created.Id, group);
#pragma warning restore CS0618
            return Task.CompletedTask;
        });
        return created!;
    }

    private static async Task<long> Save(HttpClient client, string route, string title, bool isGlobal)
    {
        using var response = await client.PostAsJsonAsync($"{route}/{Report}/saved", new { title, isGlobal, state = new { page = new { index = 1, size = 10 } } });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{route}: {response.StatusCode} {body}");
        return JsonSerializer.Deserialize<JsonElement>(body).GetProperty("id").GetInt64();
    }
}
