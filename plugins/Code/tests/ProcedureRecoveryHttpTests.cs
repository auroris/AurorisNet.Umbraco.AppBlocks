using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using AurorisNet.AppBlocks.Code;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.DataSources;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Umbraco.Cms.Core.Services;
using Umbraco.Extensions;

namespace AurorisNet.AppBlocks.Tests;

public sealed partial class DataSourceAuthoringHttpTests
{
    private const string ProcedureApi = "/umbraco/management/api/v1/appblocks/procedures";
    private const string FileApi = "/umbraco/management/api/v1/appblocks/code/file";

    private static async Task<JsonElement> ProcedureChangeAsync(HttpClient client, string action, object change)
    {
        using var result = await client.PostAsJsonAsync(ProcedureApi + "/" + action, change);
        Assert.True(result.IsSuccessStatusCode, await result.Content.ReadAsStringAsync());
        return await result.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Registration_preserves_edits_and_a_failed_build_cannot_expose_old_code_to_new_callers()
    {
        await using var app = BuildSite("Development");
        try
        {
            var address = await StartAsync(app);
            using var admin = await SignInAsync(address, "authoring@example.test", "Authoring!Test5278");
            using var visitor = SiteDiagnostics.CreateClient(address);
            const string path = "ReviewRegister.cs";
            const string original = "public sealed class ReviewRegister { public int Execute() => 41; }";
            const string edit = "public sealed class ReviewRegister { public int Execute() => 42; }";
            using var created = await admin.PostAsJsonAsync(FileApi + "/new", new { path, content = original });
            created.EnsureSuccessStatusCode();
            var file = await admin.GetFromJsonAsync<JsonElement>(FileApi + "?path=" + path);
            var hash = file.GetProperty("sourceSha256").GetString();
            var revision = (await admin.GetFromJsonAsync<JsonElement>(ProcedureApi)).GetProperty("revision").GetString();
            var definition = new { name = "ReviewRegister", codePath = path, location = "CSharp",
                method = "GET", route = "review-reg", callers = "SignedIn" };
            var change = new { revision, definition, code = edit, expectedSourceSha256 = hash };
            using var stale = await admin.PostAsJsonAsync(ProcedureApi + "/register", change with { expectedSourceSha256 = "old" });
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            using var invalid = await admin.PostAsJsonAsync(ProcedureApi + "/register", change with { code = "bad edit" });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
            Assert.Equal(original, (await admin.GetFromJsonAsync<JsonElement>(FileApi + "?path=" + path)).GetProperty("content").GetString());
            await ProcedureChangeAsync(admin, "register", change);
            var answer = await ProcedureChangeAsync(admin, "test", new { definition.name, arguments = new { } });
            Assert.Equal(42, answer.GetProperty("body").GetInt32());
            Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.GetAsync("/api/data/review-reg")).StatusCode);

            var compiler = app.Services.GetRequiredService<CodeCompilation>();
            await compiler.Folder.WriteAsync(path, "broken code", false, CancellationToken.None);
            Assert.False((await compiler.CompileAsync("test external change", CancellationToken.None, force: true)).Succeeded);
            var registry = Path.Combine(app.Environment.ContentRootPath, "App_Data", "AppBlocks", "procedures.json");
            var doc = JsonNode.Parse(await File.ReadAllTextAsync(registry))!;
            var entry = doc["procedures"]![0]!;
            entry["route"] = "review-new-route";
            entry["callers"] = "Anonymous";
            await File.WriteAllTextAsync(registry, doc.ToJsonString());
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await visitor.GetAsync("/api/data/review-new-route")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync("/api/data/review-reg")).StatusCode);
            await compiler.Folder.WriteAsync(path, edit, false, CancellationToken.None);
            Assert.True((await compiler.CompileAsync("restored", CancellationToken.None, force: true)).Succeeded);
            Assert.Equal("42", await visitor.GetStringAsync("/api/data/review-new-route"));
        }
        finally { await app.StopAsync(); }
    }

    [Fact]
    public async Task Umbraco_refuses_to_publish_an_insert_that_returns_an_HTTP_result()
    {
        await using var app = BuildSite("Development");
        try
        {
            var address = await StartAsync(app);
            using var admin = await SignInAsync(address, "authoring@example.test", "Authoring!Test5278");
            var state = await admin.GetFromJsonAsync<JsonElement>(ProcedureApi);
            await ProcedureChangeAsync(admin, "save", new { revision = state.GetProperty("revision"),
                definition = new { name = "HttpOnlyWriter", location = "CSharp", route = "http-result", method = "GET", callers = "Anonymous" },
                code = "using Microsoft.AspNetCore.Http; public sealed class HttpOnlyWriter { public IResult Execute(string title) => Results.Ok(title); }" });
            using var scope = app.Services.CreateScope();
            var contents = scope.ServiceProvider.GetRequiredService<IContentService>();
#pragma warning disable CS0618
            var root = contents.Create("Procedure sources", -1, DataSourceSchema.RootAlias);
            Assert.True(contents.Save(root).Success);
            Assert.True(contents.Publish(root, ["*"]).Success);
            var source = contents.Create("HTTP result", root.Id, DataSourceSchema.SqlAlias);
            source.SetValue("alias", "http-only");
            source.SetValue("connection", ConnectionCatalog.UmbracoConnection);
            source.SetValue("access", "Not public");
            source.SetValue("allowInsert", true);
            source.SetValue("customStatements", "-- insert\nPROCEDURE HttpOnlyWriter");
            Assert.True(contents.Save(source).Success);
            var publish = contents.Publish(source, ["*"]);
            Assert.False(publish.Success);
            Assert.Contains("HttpOnlyWriter", string.Join(" ", publish.EventMessages?.GetAll().Select(e => e.Message) ?? []));
#pragma warning restore CS0618
        }
        finally { await app.StopAsync(); }
    }

    [LocalDbFact]
    public async Task Unmanaged_collision_requires_a_current_preview_and_drift_blocks_rename_before_staging()
    {
        await using var db = await RestrictedSqlServer.CreateAsync();
        await db.Admin("CREATE PROCEDURE dbo.ReviewCollision AS SELECT 1 AS id");
        await using var app = BuildSite("Development", new() { ["ConnectionStrings:ReviewSql"] = db.AdminConnection });
        try
        {
            var address = await StartAsync(app);
            using var admin = await SignInAsync(address, "authoring@example.test", "Authoring!Test5278");
            const string name = "ReviewCollision";
            const string code = "CREATE PROCEDURE dbo.ReviewCollision AS SELECT 3 AS id";
            var definition = new { name, location = "Database", connection = "ReviewSql", schema = "dbo" };
            var state = await admin.GetFromJsonAsync<JsonElement>(ProcedureApi);
            using var failed = await admin.PostAsJsonAsync(ProcedureApi + "/save",
                new { revision = state.GetProperty("revision"), definition, code });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, failed.StatusCode);
            static JsonElement Entry(JsonElement snapshot) => Assert.Single(snapshot.GetProperty("entries").EnumerateArray());
            static object Confirm(JsonElement snapshot) => new { revision = snapshot.GetProperty("revision"), name, code,
                targets = new Dictionary<string, string> { [name] = Entry(snapshot).GetProperty("revision").GetString()! } };
            var preview = await admin.GetFromJsonAsync<JsonElement>(ProcedureApi);
            Assert.Equal("NotDeployed", Entry(preview).GetProperty("state").GetString());
            Assert.Equal(name, Entry(preview).GetProperty("observedTarget").GetProperty("objectName").GetString());
            await db.Admin("ALTER PROCEDURE dbo.ReviewCollision AS SELECT 2 AS id");
            using var stale = await admin.PostAsJsonAsync(ProcedureApi + "/overwrite", Confirm(preview));
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            Assert.Equal(2, await db.AdminScalar<int>("EXEC dbo.ReviewCollision"));
            var refreshed = await admin.GetFromJsonAsync<JsonElement>(ProcedureApi);
            var saved = await ProcedureChangeAsync(admin, "overwrite", Confirm(refreshed));
            Assert.Equal(3, await db.AdminScalar<int>("EXEC dbo.ReviewCollision"));
            await db.Admin("ALTER PROCEDURE dbo.ReviewCollision AS SELECT 4 AS id");
            using var rename = await admin.PostAsJsonAsync(ProcedureApi + "/rename", new {
                revision = saved.GetProperty("revision"), name, newName = "ReviewNewName", updateReferences = true, usages = Array.Empty<object>() });
            Assert.Equal(HttpStatusCode.Conflict, rename.StatusCode);
            Assert.Equal(0, await db.AdminScalar<int>("SELECT COUNT(*) FROM sys.procedures WHERE name='ReviewNewName'"));
            Assert.Equal(4, await db.AdminScalar<int>("EXEC dbo.ReviewCollision"));
            var drifted = await admin.GetFromJsonAsync<JsonElement>(ProcedureApi);
            Assert.Equal("Drifted", Entry(drifted).GetProperty("state").GetString());
            var imported = await ProcedureChangeAsync(admin, "import", Confirm(drifted));
            Assert.Equal("Ready", Entry(imported).GetProperty("state").GetString());
            var renamed = await ProcedureChangeAsync(admin, "rename", new { revision = imported.GetProperty("revision"), name, newName = "ReviewNewName" });
            Assert.Equal(4, await db.AdminScalar<int>("EXEC dbo.ReviewNewName"));

            // The editor can also adopt an unmanaged routine directly from the failed first save.
            await db.Admin("CREATE PROCEDURE dbo.ReviewCollision AS SELECT 5 AS id");
            using var collision = await admin.PostAsJsonAsync(ProcedureApi + "/save",
                new { revision = renamed.GetProperty("revision"), definition, code });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, collision.StatusCode);
            var snapshot = await admin.GetFromJsonAsync<JsonElement>(ProcedureApi);
            var pending = snapshot.GetProperty("entries").EnumerateArray().Single(e => e.GetProperty("state").GetString() == "NotDeployed");
            var adopted = await ProcedureChangeAsync(admin, "import", new {
                revision = snapshot.GetProperty("revision"), name, definition = pending.GetProperty("observedTarget"),
                targets = new Dictionary<string, string> { [name] = pending.GetProperty("revision").GetString()! } });
            Assert.All(adopted.GetProperty("entries").EnumerateArray(), e => Assert.Equal("Ready", e.GetProperty("state").GetString()));
            Assert.Equal(5, await db.AdminScalar<int>("EXEC dbo.ReviewCollision"));
        }
        finally { await app.StopAsync(); }
    }

    [Fact(Explicit = true)]
    public async Task Postgres_replacement_preview_round_trips_between_management_requests_without_publishing_an_edit()
    {
        var supplied = Environment.GetEnvironmentVariable("APPBLOCKS_POSTGRES_CONNECTION");
        Assert.False(string.IsNullOrWhiteSpace(supplied), "Supply a disposable database with CREATE SCHEMA permission.");
        var options = new NpgsqlConnectionStringBuilder(supplied) { Pooling = false };
        await using var control = new NpgsqlConnection(options.ConnectionString);
        await control.OpenAsync();
        var schema = "ab_preview_" + Guid.NewGuid().ToString("N");
        await using var app = BuildSite("Development", new() {
            ["ConnectionStrings:Preview"] = options.ConnectionString, ["ConnectionStrings:Preview_ProviderName"] = "postgres" });
        await using var create = new NpgsqlCommand($"CREATE SCHEMA {schema}", control);
        await create.ExecuteNonQueryAsync();
        try
        {
            var address = await StartAsync(app);
            using var admin = await SignInAsync(address, "authoring@example.test", "Authoring!Test5278");
            var initial = await admin.GetFromJsonAsync<JsonElement>(ProcedureApi);
            var definition = new { name = "lookup", location = "Database", connection = "Preview", schema };
            var saved = await ProcedureChangeAsync(admin, "save", new { revision = initial.GetProperty("revision"), definition,
                code = "CREATE FUNCTION lookup(id integer) RETURNS SETOF integer LANGUAGE sql AS $$ SELECT id $$" });
            var revision = saved.GetProperty("revision").GetString();
            const string code = "CREATE FUNCTION lookup(id integer) RETURNS SETOF bigint LANGUAGE sql AS $$ SELECT id::bigint $$";
            var answer = await ProcedureChangeAsync(admin, "save", new { revision, definition, code });
            var preview = answer.GetProperty("replacementPreview");
            Assert.Contains("bigint", preview.GetProperty("proposedIdentity").GetString());
            var unchanged = await admin.GetFromJsonAsync<JsonElement>(ProcedureApi);
            Assert.Equal(revision, unchanged.GetProperty("revision").GetString());
            var confirmed = await ProcedureChangeAsync(admin, "save",
                new { revision, definition, code, replacementToken = preview.GetProperty("token").GetString() });
            Assert.Equal("Ready", confirmed.GetProperty("entries")[0].GetProperty("state").GetString());
            Assert.NotEqual(revision, confirmed.GetProperty("revision").GetString());
        }
        finally
        {
            await app.StopAsync();
            await using var drop = new NpgsqlCommand($"DROP SCHEMA {schema} CASCADE", control);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
