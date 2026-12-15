using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Setup;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Services;
using Umbraco.Extensions;

namespace AurorisNet.AppBlocks.Tests;

public sealed partial class DataSourceAuthoringHttpTests
{
    [Fact]
    public async Task Registered_procedures_share_routes_and_execute_with_resolved_callers()
    {
        const string api = "/umbraco/management/api/v1/appblocks/procedures";
        await using var app = BuildSite("Production", new() { ["AppBlocks:WebsiteIdentity:IncludeBackOfficeUsers"] = "true" });
        app.MapGet("/__tests/session/{scheme}/{id}", async (string scheme, string id, HttpContext http) =>
        {
            var auth = scheme == "member" ? IdentityConstants.ApplicationScheme : Constants.Security.BackOfficeExposedAuthenticationType;
            await http.SignInAsync(auth, new ClaimsPrincipal(new ClaimsIdentity(
                [new(ClaimTypes.NameIdentifier, id), new(ClaimTypes.Name, "Test")], auth)));
            // The test site listens only on loopback HTTP. Match PublicSite's test-only cookie setup.
            http.Response.Headers.SetCookie = http.Response.Headers.SetCookie.Select(c =>
                System.Text.RegularExpressions.Regex.Replace(c!, "; *secure(?=;|$)", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase)).ToArray();
        });
        try
        {
            var address = await StartAsync(app);
            using var admin = await SignInAsync(address, "authoring@example.test", "Authoring!Test5278");
            using var anonymous = SiteDiagnostics.CreateClient(address);
            var site = new ProceduresClient(anonymous);
            Assert.False((await anonymous.GetAsync(api)).IsSuccessStatusCode);
            var state = await admin.GetFromJsonAsync<JsonElement>(api);
            string Revision() => state.GetProperty("revision").GetString()!;
            async Task Change(string operation, object body)
            {
                using var changed = await admin.PostAsJsonAsync(api + "/" + operation, body);
                var json = await changed.Content.ReadAsStringAsync();
                Assert.True(changed.IsSuccessStatusCode, $"{operation} {changed.StatusCode} {json}");
                state = JsonSerializer.Deserialize<JsonElement>(json);
            }
            var first = Revision();
            const string code = """
                public sealed class ReadOrder
                {
                    public object Execute(int id, string abMemberGroups, string label = "none")
                        => new { id, label, groups = abMemberGroups };
                }
                """;
            var definition = new { name = "ReadOrder", location = "CSharp", method = "GET", route = "order/:id", callers = "Anonymous" };
            await Change("save", new { revision = first, definition, code });
            Assert.Equal("Ready", state.GetProperty("entries")[0].GetProperty("state").GetString());
            foreach (var testAs in new[] { "Anonymous", "MemberGroups", "Administrator" })
            {
                using var test = await admin.PostAsJsonAsync(api + "/test", new { name = "ReadOrder", testAs, arguments = new { id = 2 } });
                Assert.True(test.IsSuccessStatusCode, testAs + " " + await test.Content.ReadAsStringAsync());
            }
            Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync(api + "/save", new { revision = first, definition, code })).StatusCode);

            using var get = await site.GetAsync("order/42", "label=hello&id=7&abMemberGroups=Managers");
            var text = await get.Content.ReadAsStringAsync();
            Assert.True(get.IsSuccessStatusCode, $"{get.StatusCode} {text}");
            Assert.True(get.Headers.CacheControl?.NoStore);
            var item = JsonSerializer.Deserialize<JsonElement>(text);
            Assert.Equal(42, item.GetProperty("id").GetInt32());
            Assert.Equal("hello", item.GetProperty("label").GetString());
            Assert.Equal("", item.GetProperty("groups").GetString());
            Assert.Equal(HttpStatusCode.BadRequest, (await site.GetAsync("order/no")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await site.PostJsonAsync("unknown", new { })).StatusCode);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, (await site.PostJsonAsync("order/42", new { })).StatusCode);

            var post = new { name = "WriteOrder", location = "CSharp", method = "POST", route = "order/:id",
                callers = "Anonymous", allowAnonymousPost = true };
            var write = code.Replace("ReadOrder", "WriteOrder", StringComparison.Ordinal);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PostAsJsonAsync(api + "/save",
                new { revision = Revision(), definition = post with { allowAnonymousPost = false }, code = write })).StatusCode);
            await Change("save", new { revision = Revision(), definition = post, code = write });
            using var wrong = await anonymous.DeleteAsync("/api/data/order/42");
            Assert.Equal(HttpStatusCode.MethodNotAllowed, wrong.StatusCode);
            Assert.Equal(["GET", "POST"], wrong.Content.Headers.Allow.Order());
            using var sent = await site.PostJsonAsync("order/42", new { label = "body", id = 7 });
            Assert.Equal("body", (await sent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("label").GetString());
            using var form = await site.PostFormAsync("order/42", new Dictionary<string, string> { ["label"] = "form" });
            Assert.Equal("form", (await form.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("label").GetString());
            using var multipart = new MultipartFormDataContent();
            multipart.Add(new ByteArrayContent([1]), "label", "probe.txt");
            Assert.Equal(HttpStatusCode.BadRequest, (await anonymous.PostAsync("/api/data/order/42", multipart)).StatusCode);
            using var plain = new StringContent("text", Encoding.UTF8, "text/plain");
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await anonymous.PostAsync("/api/data/order/42", plain)).StatusCode);
            using var duplicate = new StringContent("""{"label": "one", "Label": "two"}""", Encoding.UTF8, "application/json");
            Assert.Equal(HttpStatusCode.BadRequest, (await anonymous.PostAsync("/api/data/order/42", duplicate)).StatusCode);
            using var invalid = await site.PostJsonAsync("order/wrong", new { label = new[] { 1, 2 } });
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            var problems = (await invalid.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
            Assert.True(problems.TryGetProperty("id", out _));
            Assert.True(problems.TryGetProperty("label", out _));
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await site.PostJsonAsync("order/42", new { label = new string('x', 1048576) })).StatusCode);

            using var policyEdit = await admin.PostAsJsonAsync("/umbraco/management/api/v1/appblocks/code/file/new", new
            {
                path = "OrderPolicy.cs", content = """
                    using System.Threading;
                    using System.Threading.Tasks;
                    using AurorisNet.AppBlocks.Procedures;
                    public sealed class OrderPolicy : IProcedurePolicy
                    {
                        public ValueTask<bool> IsAllowedAsync(ProcedurePolicyContext context, CancellationToken ct)
                        {
                            if (context.Arguments.TryGetValue("id", out var value) && value is int id)
                            {
                                if (id == 13) throw new ProcedureRefusal("Order closed.", "id");
                                if (id == 14) return ValueTask.FromResult(false);
                            }
                            return ValueTask.FromResult(true);
                        }
                    }
                    """
            });
            Assert.True(policyEdit.IsSuccessStatusCode, await policyEdit.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.Unauthorized, (await site.GetAsync("order/14")).StatusCode);
            using var closed = await site.GetAsync("order/13");
            Assert.Equal(HttpStatusCode.UnprocessableEntity, closed.StatusCode);
            Assert.Equal("Order closed.", (await closed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").GetProperty("id")[0].GetString());
            using var anonymousDeniedTest = await admin.PostAsJsonAsync(api + "/test", new { name = "ReadOrder", testAs = "Anonymous", arguments = new { id = 14 } });
            Assert.Equal(HttpStatusCode.OK, anonymousDeniedTest.StatusCode);
            Assert.Equal(401, (await anonymousDeniedTest.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetInt32());
            using var adminDeniedTest = await admin.PostAsJsonAsync(api + "/test", new { name = "ReadOrder", testAs = "Administrator", arguments = new { id = 14 } });
            Assert.Equal(HttpStatusCode.OK, adminDeniedTest.StatusCode);
            Assert.Equal(403, (await adminDeniedTest.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetInt32());
            using var refusedTest = await admin.PostAsJsonAsync(api + "/test", new { name = "ReadOrder", testAs = "Administrator", arguments = new { id = 13 } });
            Assert.Equal(HttpStatusCode.OK, refusedTest.StatusCode);
            var refusedBody = await refusedTest.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(422, refusedBody.GetProperty("status").GetInt32());
            Assert.Equal("Order closed.", refusedBody.GetProperty("body").GetProperty("errors").GetProperty("id")[0].GetString());

            await using (var scope = app.Services.CreateAsyncScope())
            {
                var members = scope.ServiceProvider.GetRequiredService<IMemberService>();
                var member = members.CreateMemberWithIdentity("proc", "proc@example.test", "Procedure visitor", "Member", isApproved: true);
                members.Save(member);
                foreach (var (scheme, id, identity) in new[]
                {
                    ("member", member.Id.ToString(), ProcedureIdentity.Member),
                    ("backoffice", Constants.Security.SuperUserKey.ToString(), ProcedureIdentity.BackOffice),
                })
                {
                    using var client = SiteDiagnostics.CreateClient(address);
                    (await client.GetAsync($"/__tests/session/{scheme}/{id}")).EnsureSuccessStatusCode();
                    var signedIn = new ProceduresClient(client);
                    Assert.Equal(HttpStatusCode.Forbidden, (await signedIn.GetAsync("order/14")).StatusCode);
                    Assert.Equal(HttpStatusCode.BadRequest, (await signedIn.PostJsonAsync("order/12", new { })).StatusCode);
                    using var accepted = await signedIn.PostJsonAsync("order/12", new { }, identity);
                    Assert.True(accepted.IsSuccessStatusCode, scheme + " " + await accepted.Content.ReadAsStringAsync());
                }
                var invoker = scope.ServiceProvider.GetRequiredService<IProcedureInvoker>();
                var result = await invoker.InvokeAsync(new("ReadOrder", "Read", ConnectionCatalog.UmbracoConnection,
                    new Dictionary<string, object?>(), new Dictionary<string, object?> { ["id"] = 11 },
                    DataSourceUser.Anonymous, new ClaimsPrincipal(new ClaimsIdentity())));
                Assert.Equal("11", result.Rows.Single()["id"]?.ToString());
            }

            await Change("rename", new { revision = Revision(), name = "ReadOrder", newName = "ReadOrderAgain", updateReferences = true });
            Assert.True((await site.GetAsync("order/42")).IsSuccessStatusCode);
            await Change("delete", new { revision = Revision(), name = "ReadOrderAgain" });
            Assert.Equal(HttpStatusCode.MethodNotAllowed, (await site.GetAsync("order/42")).StatusCode);
            await Change("delete", new { revision = Revision(), name = "WriteOrder" });
            Assert.Equal(HttpStatusCode.NotFound, (await site.GetAsync("order/42")).StatusCode);
        }
        finally { await app.StopAsync(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Create_only_source_tracks_published_and_draft_calls_through_rename_and_typed_delete(bool upgrade)
    {
        const string api = "/umbraco/management/api/v1/appblocks/procedures";
        await using var app = BuildSite("Production");
        try
        {
            var address = await StartAsync(app);
            using var admin = await SignInAsync(address, "authoring@example.test", "Authoring!Test5278");
            var state = await admin.GetFromJsonAsync<JsonElement>(api);
            string Revision() => state.GetProperty("revision").GetString()!;
            var definition = new { name = "AddNote", location = "CSharp" };
            using var created = await admin.PostAsJsonAsync(api + "/save", new { revision = Revision(), definition,
                code = "public sealed class AddNote { public void Execute(string title) {} }" });
            Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
            state = await created.Content.ReadFromJsonAsync<JsonElement>();
            Guid key;
            using (var scope = app.Services.CreateScope())
            {
                var contents = scope.ServiceProvider.GetRequiredService<IContentService>();
                var types = scope.ServiceProvider.GetRequiredService<IContentTypeService>();
                var installed = types.Get(DataSourceSchema.SqlAlias)!;
                var sourceProperty = installed.PropertyTypes.Single(p => p.Alias == "source");
                if (upgrade)
                {
                    // The preceding release marked source mandatory. Exercise Umbraco's in-place update.
                    sourceProperty.Mandatory = true;
                    Assert.True((await types.UpdateAsync(installed, Constants.Security.SuperUserKey)).Success);
                    Assert.True(types.Get(installed.Key)!.PropertyTypes.Single(p => p.Alias == "source").Mandatory);
                    await scope.ServiceProvider.GetRequiredService<SchemaInstaller>().UpdateAsync(TestContext.Current.CancellationToken);
                }
                var updated = types.Get(installed.Key)!.PropertyTypes.Single(p => p.Alias == "source");
                Assert.False(updated.Mandatory);
                Assert.Equal(sourceProperty.Key, updated.Key);
#pragma warning disable CS0618
                var root = contents.Create("Procedure sources", -1, DataSourceSchema.RootAlias);
                Assert.True(contents.Save(root).Success);
                Assert.True(contents.Publish(root, ["*"]).Success);
                var source = contents.Create("Note writer", root.Id, DataSourceSchema.SqlAlias);
                source.SetValue("alias", "add-note");
                source.SetValue("connection", ConnectionCatalog.UmbracoConnection);
                source.SetValue("access", "Not public");
                source.SetValue("allowInsert", true);
                source.SetValue("customStatements", "-- insert\nPROCEDURE AddNote");
                Assert.True(contents.Save(source).Success);
                key = source.Key;
                var publish = contents.Publish(source, ["*"]);
                Assert.True(publish.Success, string.Join(" ", publish.EventMessages?.GetAll().Select(e => e.Message) ?? []));
                source.SetValue("customStatements", "-- insert\nPROCEDURE AddNote(title => 'draft')");
                Assert.True(contents.Save(source).Success);
#pragma warning restore CS0618
            }
            var usages = await admin.GetFromJsonAsync<JsonElement>(api + "/usages?name=AddNote");
            Assert.Contains(usages.EnumerateArray(), u => u.GetProperty("key").GetGuid() == key);
            using var rename = await admin.PostAsJsonAsync(api + "/rename", new { revision = Revision(), name = "AddNote",
                newName = "CreateNote", updateReferences = true, usages });
            Assert.True(rename.IsSuccessStatusCode, await rename.Content.ReadAsStringAsync());
            state = await rename.Content.ReadFromJsonAsync<JsonElement>();
            using (var scope = app.Services.CreateScope())
            {
                var source = scope.ServiceProvider.GetRequiredService<IContentService>().GetById(key)!;
                Assert.True(source.Edited);
                var value = Assert.Single(source.Properties.Single(p => p.Alias == "customStatements").Values);
                Assert.Equal("-- insert\nPROCEDURE CreateNote", value.PublishedValue);
                Assert.Equal("-- insert\nPROCEDURE CreateNote(title => 'draft')", value.EditedValue);
            }
            using var refused = await admin.PostAsJsonAsync(api + "/delete", new { revision = Revision(), name = "CreateNote" });
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            using var removed = await admin.PostAsJsonAsync(api + "/delete",
                new { revision = Revision(), name = "CreateNote", confirmation = "CreateNote" });
            Assert.True(removed.IsSuccessStatusCode, await removed.Content.ReadAsStringAsync());
        }
        finally { await app.StopAsync(); }
    }

    [Fact]
    public async Task Read_only_site_preserves_an_unavailable_route_and_rejects_editor_writes_and_tests()
    {
        await using var app = BuildSite("Production", new() { ["AppBlocks:Code:CSharp"] = "false", ["AppBlocks:Code:ReadOnly"] = "true" });
        var folder = Directory.CreateDirectory(Path.Combine(app.Environment.ContentRootPath, "App_Data", "AppBlocks"));
        await File.WriteAllTextAsync(Path.Combine(folder.FullName, "procedures.json"), """
            {"procedures":[{"name":"Offline","location":"CSharp","codePath":"Procedures/Offline.cs",
              "route":"offline","method":"GET","callers":"Anonymous"}]}
            """);
        try
        {
            var address = await StartAsync(app);
            using var admin = await SignInAsync(address, "authoring@example.test", "Authoring!Test5278");
            using var anonymous = SiteDiagnostics.CreateClient(address);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await new ProceduresClient(anonymous).GetAsync("offline")).StatusCode);
            const string root = "/umbraco/management/api/v1/appblocks/";
            foreach (var path in new[] { "procedures/save", "procedures/delete", "procedures/test", "procedures/deploy-all", "procedures/rebuild" })
                Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync(root + path, new { name = "Offline" })).StatusCode);
            using var edit = await admin.PostAsJsonAsync(root + "code/file/new", new { path = "Probe.cs", content = "class Probe {}" });
            Assert.Equal(HttpStatusCode.Conflict, edit.StatusCode);
        }
        finally { await app.StopAsync(); }
    }
}
