using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.Tests;

[CollectionDefinition("Standalone Umbraco", DisableParallelization = true)]
public sealed class StandaloneUmbracoCollection;

/// <summary>The endpoints on a running site: who may use them, and a run through the site's own connections.</summary>
[Trait("Category", "Site")]
[Collection("Standalone Umbraco")]
public sealed class SqlWorkspaceSiteTests
{
    private const string Api = "/umbraco/management/api/v1/appblocks/sql/";

    [Fact]
    public async Task An_administrator_runs_sql_on_the_sites_databases_and_nobody_else_does()
    {
        await using var site = await BlockSite.BootAsync();
        object Body(string sql, string connection = "AppBlocksDb", bool confirmed = false) => new { id = Guid.NewGuid(), connection, sql, from = 0, to = sql.Length, confirmed };
        using (var anonymous = site.CreateClient())
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(Api + "run", Body("SELECT 1"))).StatusCode);
        string[] reads = ["catalog?connection=AppBlocksDb", "columns?connection=AppBlocksDb&table=parts"];
        const string password = "Editor!Test5278";
        var user = await site.CreateUserAsync("sqleditor", "sqleditor@example.test", "SQL editor");
        await site.SetPasswordAsync(user, password);
        using (var editor = await site.SignInManagementApiAsync("sqleditor", password))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await editor.PostAsJsonAsync(Api + "run", Body("SELECT 1"))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await editor.PostAsync(Api + "cancel/" + Guid.NewGuid(), null)).StatusCode);
            foreach (var path in reads) Assert.Equal(HttpStatusCode.Forbidden, (await editor.GetAsync(Api + path)).StatusCode);
        }

        using var administrator = await site.SignInAsAdministratorAsync();
        async Task<JsonElement> Run(object body)
        {
            using var response = await administrator.PostAsJsonAsync(Api + "run", body);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        var made = await Run(Body("CREATE TABLE parts (id INTEGER PRIMARY KEY, name TEXT); INSERT INTO parts VALUES (1, 'Bolt'), (2, :USER_EMAIL);"));
        Assert.Equal(2, made.GetProperty("outcomes")[1].GetProperty("affected").GetInt32());
        // What the builder draws from, as the browser reads it.
        var catalog = await administrator.GetFromJsonAsync<JsonElement>(Api + reads[0]);
        Assert.Equal("sqlite", catalog.GetProperty("dialect").GetString());
        Assert.Contains("""{"schema":null,"name":"parts","bare":true,"key":["id"]}""", catalog.GetProperty("tables").EnumerateArray().Select(table => table.GetRawText()));
        Assert.Equal("""[{"schema":null,"name":"parts","columns":[{"name":"id","type":"INTEGER"},{"name":"name","type":"TEXT"}]},null]""",
            await administrator.GetStringAsync(Api + reads[1] + "&table=missing"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await administrator.GetAsync(Api + "catalog?connection=Missing")).StatusCode);
        var asked = await Run(Body("DELETE FROM parts"));
        Assert.Equal("DELETE FROM parts", asked.GetProperty("unfiltered")[0].GetString());
        var read = (await Run(Body("SELECT id, name, NULL AS none FROM parts ORDER BY id"))).GetProperty("outcomes")[0].GetProperty("results")[0];
        Assert.Equal(["id", "name", "none"], read.GetProperty("columns").EnumerateArray().Select(column => column.GetProperty("name").GetString()!));
        Assert.Equal("""["1","Bolt",null]""", read.GetProperty("rows")[0].GetRawText());
        Assert.Contains("@", read.GetProperty("rows")[1][1].GetString());
        Assert.Equal(2, (await Run(Body("DELETE FROM parts", confirmed: true))).GetProperty("outcomes")[0].GetProperty("affected").GetInt32());
        var umbraco = await Run(Body("SELECT count(*) FROM umbracoUser", "UmbracoDb"));
        Assert.Equal("2", umbraco.GetProperty("outcomes")[0].GetProperty("results")[0].GetProperty("rows")[0][0].GetString());
        Assert.NotEqual("", (await Run(Body("SELECT 1", "Missing"))).GetProperty("error").GetString());
        // The audit log says who changed a database here, and nothing of a run that only read.
        using var scope = site.CreateScope();
        var entries = (await scope.ServiceProvider.GetRequiredService<IAuditService>().GetItemsAsync(0, 200)).Items.Where(item => item.EntityType == "AppBlocks SQL").ToArray();
        Assert.Equal(2, entries.Length);
        Assert.All(entries, entry => Assert.Equal("Ran SQL on the connection \"AppBlocksDb\"", entry.Comment));
        Assert.Equal(HttpStatusCode.NotFound, (await administrator.PostAsync(Api + "cancel/" + Guid.NewGuid(), null)).StatusCode);
    }
}
