using System.Net;
using System.Net.Http.Json;
using AurorisNet.AppBlocks.Api;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Management;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>What administrators do on the AppBlocks screens is in Umbraco's audit log under their name, without a secret, SQL or a value.</summary>
[Collection("Standalone Umbraco")]
public sealed class BackOfficeAuditTests
{
    private const string Api = "/umbraco/management/api/v1/";

    [Fact]
    public async Task Changes_and_tests_name_what_was_acted_on_and_by_whom_and_never_the_secret_or_the_SQL()
    {
        await using var site = await BlockSite.BootAsync();
        using var admin = await site.SignInAsAdministratorAsync();
        using var scope = site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentService>();
#pragma warning disable CS0618
        var sources = contents.Create("Sources", -1, DataSourceSchema.RootAlias); contents.Save(sources);
        var endpoints = contents.Create("Endpoints", -1, ApiEndpointCatalog.RootAlias); contents.Save(endpoints);
#pragma warning restore CS0618
        async Task Post(string path, object body, HttpStatusCode expected = HttpStatusCode.OK)
        {
            using var answer = await admin.PostAsJsonAsync(Api + path, body);
            Assert.True(answer.StatusCode == expected, await answer.Content.ReadAsStringAsync());
        }

        const string secret = "a-password-nobody-should-read", sql = "SELECT 'a value nobody should read' AS TITLE";
        await Post("appblocks/connections", new SaveConnection("Orders", "sqlServer", "Server=localhost;User ID=app;Password=" + secret));
        await Post("appblocks/connections", new SaveConnection("Orders", "sqlServer", null));
        await Post("appblocks/connections", new SaveConnection("Orders", "sqlServer", "Server=other;User ID=app;Password=" + secret));
        // A refused change is no change.
        await Post("appblocks/connections", new SaveConnection("AppBlocksDb", "sqlite", "Data Source=x.db"), HttpStatusCode.UnprocessableEntity);
        await Post("appblocks/connections/test", new SaveConnection("AppBlocksDb", "sqlite", "Data Source=" + secret), HttpStatusCode.UnprocessableEntity);
        await Post("appblocks/time-zone", new SaveTimeZone("America/Edmonton"));
        await Post("appblocks/time-zone", new SaveTimeZone(null));
        await Post("data-sources/test", new { parentKey = sources.Key, values = new { alias = "titles", access = "Public", connection = ConnectionCatalog.ApplicationConnection, source = sql } });
        await Post("api-endpoints/test", new { parentKey = endpoints.Key, values = new { alias = "titles.api", route = "titles", access = "Public", connection = ConnectionCatalog.ApplicationConnection, sql } });
        // A definition that cannot be read runs nothing.
        await Post("data-sources/test", new { parentKey = sources.Key, values = new { alias = "", source = sql } });
        await Post("appblocks/definitions/reinstall", new { });

        var user = scope.ServiceProvider.GetRequiredService<IUserService>().GetAll(0, 10, out _).Single().Id;
        // The service answers with the newest first.
        var entries = (await scope.ServiceProvider.GetRequiredService<IAuditService>().GetItemsAsync(0, 200)).Items
            .Where(item => item.EntityType?.StartsWith("AppBlocks ", StringComparison.Ordinal) == true).Reverse().ToArray();
        Assert.All(entries, entry => Assert.Equal(user, entry.UserId));
        Assert.Equal([
            (AuditType.New, "AppBlocks connection", "Added the connection \"Orders\" (SQL Server)"),
            (AuditType.Save, "AppBlocks connection", "Changed the connection \"Orders\" (SQL Server, with its connection string kept)"),
            (AuditType.Save, "AppBlocks connection", "Changed the connection \"Orders\" (SQL Server)"),
            (AuditType.Custom, "AppBlocks connection", "Tested the connection \"AppBlocksDb\" with a connection string not saved yet"),
            (AuditType.Save, "AppBlocks settings", "Set the site's time zone to America/Edmonton"),
            (AuditType.Save, "AppBlocks settings", "Cleared the site's time zone"),
            (AuditType.Custom, "AppBlocks data source", "Ran the test of the data source \"New data source\" (titles) on the connection AppBlocksDb"),
            (AuditType.Custom, "AppBlocks API endpoint", "Ran the test of the API endpoint \"New API endpoint\" (titles.api) on the connection AppBlocksDb"),
        ], entries.Where(entry => entry.EntityType != "AppBlocks definitions").Select(entry => (entry.AuditType, entry.EntityType!, entry.Comment!)));
        Assert.StartsWith("Reinstalled the AppBlocks definitions: ", Assert.Single(entries, entry => entry.EntityType == "AppBlocks definitions").Comment);
    }
}
