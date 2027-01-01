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
using Microsoft.Extensions.Logging;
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
        var log = new CapturedLog();
        await using var app = BuildSite("Production", new() { ["AppBlocks:WebsiteIdentity:IncludeBackOfficeUsers"] = "true" }, log);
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
            // One route and method has one answer, so a second procedure cannot take it.
            using var twin = await admin.PostAsJsonAsync(api + "/save", new { revision = Revision(),
                definition = definition with { name = "ReadOrderTwin" }, code = code.Replace("ReadOrder", "ReadOrderTwin", StringComparison.Ordinal) });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, twin.StatusCode);
            Assert.Contains("already answers this route and method", await twin.Content.ReadAsStringAsync());
            Assert.Equal(["ReadOrder"], (await admin.GetFromJsonAsync<JsonElement>(api)).GetProperty("entries").EnumerateArray()
                .Select(entry => entry.GetProperty("definition").GetProperty("name").GetString()!));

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
            // The limit counts the body's bytes, whether the request declares its length or sends the body in chunks.
            async Task<HttpStatusCode> Sized(int bytes, bool chunked)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/api/data/order/42") {
                    Content = new StringContent("{\"label\":\"" + new string('x', bytes - 12) + "\"}", Encoding.UTF8, "application/json"),
                };
                if (chunked) request.Headers.TransferEncodingChunked = true;
                using var answer = await anonymous.SendAsync(request);
                return answer.StatusCode;
            }
            foreach (var chunked in new[] { false, true })
            {
                Assert.Equal(HttpStatusCode.OK, await Sized(1048576, chunked));
                Assert.Equal(HttpStatusCode.RequestEntityTooLarge, await Sized(1048577, chunked));
            }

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
                                if (id == 15) throw new System.InvalidOperationException("Order 15 is broken.");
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

            // A policy that fails is logged with where it failed; its message, which may hold what the caller sent, only for debugging.
            using (var failed = await site.GetAsync("order/15")) Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
            var failure = Assert.Single(log.Entries, entry => entry.Level == LogLevel.Error && entry.Category.EndsWith(".ProcedureRunner", StringComparison.Ordinal)).Message;
            Assert.Contains("ReadOrder", failure);
            Assert.Contains("System.InvalidOperationException", failure);
            Assert.Contains("OrderPolicy.IsAllowedAsync", failure);
            Assert.DoesNotContain("Order 15 is broken.", failure);
            Assert.Contains(log.Entries, entry => entry.Level == LogLevel.Debug && entry.Message.Contains("Order 15 is broken.", StringComparison.Ordinal));

            // A policy the compiler left out is one nobody can ask, so no procedure runs until it is corrected.
            var compilation = app.Services.GetRequiredService<AurorisNet.AppBlocks.Code.CodeCompilation>();
            var tooLarge = Path.Combine(compilation.Folder.Root, "TooLarge.cs");
            await File.WriteAllTextAsync(tooLarge, "public sealed class TooLarge : IProcedurePolicy { } // " + new string('x', AurorisNet.AppBlocks.Code.CodeFolder.MaxFileBytes));
            await compilation.CompileAsync("test", default);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await site.GetAsync("order/42")).StatusCode);
            File.Delete(tooLarge);
            await compilation.CompileAsync("test", default);
            Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("order/42")).StatusCode);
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
                // A Member-groups route admits a Member in one of its groups and nobody else, and it closes for everyone
                // once a group it names is deleted.
                var memberGroups = scope.ServiceProvider.GetRequiredService<IMemberGroupService>();
                foreach (var group in new[] { "Managers", "Auditors" })
                    Assert.True((await memberGroups.CreateAsync(new Umbraco.Cms.Core.Models.MemberGroup { Name = group })).Success);
                var manager = members.CreateMemberWithIdentity("manager", "manager@example.test", "Procedure manager", "Member", isApproved: true);
                members.Save(manager);
                members.AssignRole(manager.Id, "Managers");
                await Change("save", new { revision = Revision(), code = code.Replace("ReadOrder", "ManagersOnly", StringComparison.Ordinal),
                    definition = new { name = "ManagersOnly", location = "CSharp", method = "GET", route = "managers/:id", callers = "MemberGroups",
                        memberGroups = new[] { "Managers", "Auditors" } } });
                async Task<HttpResponseMessage> ManagersOnly(string? scheme = null, string? id = null)
                {
                    using var caller = SiteDiagnostics.CreateClient(address);
                    if (scheme != null) (await caller.GetAsync($"/__tests/session/{scheme}/{id}")).EnsureSuccessStatusCode();
                    return await new ProceduresClient(caller).GetAsync("managers/5");
                }
                Assert.Equal(HttpStatusCode.Unauthorized, (await ManagersOnly()).StatusCode);
                Assert.Equal(HttpStatusCode.Forbidden, (await ManagersOnly("member", member.Id.ToString())).StatusCode);
                Assert.Equal(HttpStatusCode.Forbidden, (await ManagersOnly("backoffice", Constants.Security.SuperUserKey.ToString())).StatusCode);
                using (var admitted = await ManagersOnly("member", manager.Id.ToString()))
                {
                    Assert.True(admitted.IsSuccessStatusCode, $"{admitted.StatusCode} {await admitted.Content.ReadAsStringAsync()}");
                    Assert.Equal("Managers", (await admitted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("groups").GetString());
                }
                var auditors = (await memberGroups.GetAllAsync()).Single(group => group.Name == "Auditors");
                Assert.True((await memberGroups.DeleteAsync(auditors.Key)).Success);
                Assert.Equal(HttpStatusCode.Forbidden, (await ManagersOnly("member", manager.Id.ToString())).StatusCode);
                await Change("delete", new { revision = Revision(), name = "ManagersOnly" });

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

    /// <summary>
    /// The C# editor's own routes on a real server. A file a procedure owns changes only through Procedures, where its registration
    /// changes with it, and no request reads or writes outside the folder.
    /// </summary>
    [Fact]
    public async Task Code_endpoints_leave_a_procedures_file_alone_and_stay_inside_the_folder()
    {
        const string root = "/umbraco/management/api/v1/appblocks/";
        await using var app = BuildSite("Production");
        try
        {
            var address = await StartAsync(app);
            using var admin = await SignInAsync(address, "authoring@example.test", "Authoring!Test5278");
            var state = await admin.GetFromJsonAsync<JsonElement>(root + "procedures");
            const string code = "public sealed class Lookup { public void Execute(string title) {} }";
            using var saved = await admin.PostAsJsonAsync(root + "procedures/save", new {
                revision = state.GetProperty("revision").GetString(), definition = new { name = "Lookup", location = "CSharp" }, code });
            Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
            var folder = app.Services.GetRequiredService<AurorisNet.AppBlocks.Code.CodeCompilation>().Folder.Root;
            var owned = Path.Combine(folder, "Procedures", "Lookup.cs");
            Assert.Equal(code, await File.ReadAllTextAsync(owned));

            const string secret = "// kept-beside-the-code-folder";
            async Task Expect(HttpStatusCode status, string operation, object body, string? reason = null)
            {
                using var response = await admin.PostAsJsonAsync(root + "code/" + operation, body);
                var text = await response.Content.ReadAsStringAsync();
                Assert.True(status == response.StatusCode, $"{operation} {JsonSerializer.Serialize(body)}: {response.StatusCode} {text}");
                if (reason != null) Assert.Contains(reason, text);
            }
            async Task ExpectRead(HttpStatusCode status, string path)
            {
                using var response = await admin.GetAsync(root + "code/file?path=" + Uri.EscapeDataString(path));
                var text = await response.Content.ReadAsStringAsync();
                Assert.True(status == response.StatusCode, $"read {path}: {response.StatusCode} {text}");
                Assert.DoesNotContain(secret, text);
            }
            await Expect(HttpStatusCode.OK, "file/new", new { path = "Helpers/Probe.cs", content = "public static class Probe { }" });

            // The registration decides, in any spelling of the path: Windows opens the same file under either case.
            const string owns = "belongs to a registered procedure";
            foreach (var path in new[] { "Procedures/Lookup.cs", "procedures/LOOKUP.cs", "Procedures\\Lookup.cs" })
            {
                await Expect(HttpStatusCode.UnprocessableEntity, "file", new { path, content = "// replaced" }, owns);
                await Expect(HttpStatusCode.UnprocessableEntity, "file/new", new { path, content = "// replaced" }, owns);
                await Expect(HttpStatusCode.UnprocessableEntity, "delete", new { path }, owns);
                await Expect(HttpStatusCode.UnprocessableEntity, "rename", new { from = path, to = "Procedures/Moved.cs" }, owns);
                await Expect(HttpStatusCode.UnprocessableEntity, "rename", new { from = "Helpers/Probe.cs", to = path }, owns);
            }
            foreach (var path in new[] { "Procedures", "procedures" })
            {
                await Expect(HttpStatusCode.UnprocessableEntity, "delete", new { path }, owns);
                await Expect(HttpStatusCode.UnprocessableEntity, "rename", new { from = path, to = "Elsewhere" }, owns);
                await Expect(HttpStatusCode.UnprocessableEntity, "rename", new { from = "Helpers", to = path }, owns);
            }

            // No spelling of a path reaches a file beside the folder, to read it, replace it, move it or move something onto it.
            var outside = Path.Combine(Path.GetDirectoryName(folder)!, "Outside.cs");
            await File.WriteAllTextAsync(outside, secret);
            foreach (var path in new[] { "../Outside.cs", "..\\Outside.cs", "Helpers/../../Outside.cs", "/Outside.cs", outside, "C:/Outside.cs", ".hidden.cs", "Helpers/CON.cs" })
            {
                await Expect(HttpStatusCode.UnprocessableEntity, "file/new", new { path, content = "// escaped" });
                await Expect(HttpStatusCode.UnprocessableEntity, "file", new { path, content = "// escaped" });
                await Expect(HttpStatusCode.UnprocessableEntity, "delete", new { path });
                await Expect(HttpStatusCode.UnprocessableEntity, "rename", new { from = "Helpers/Probe.cs", to = path });
                await Expect(HttpStatusCode.UnprocessableEntity, "rename", new { from = path, to = "Helpers/Taken.cs" });
                await ExpectRead(HttpStatusCode.UnprocessableEntity, path);
            }
            await Expect(HttpStatusCode.UnprocessableEntity, "folder", new { path = "../Beside" });
            await Expect(HttpStatusCode.UnprocessableEntity, "file/new", new { path = "Helpers/Probe.txt", content = "not C#" });
            await ExpectRead(HttpStatusCode.UnprocessableEntity, "Helpers/Probe.txt");
            Assert.Equal(secret, await File.ReadAllTextAsync(outside));
            Assert.False(Directory.Exists(Path.Combine(Path.GetDirectoryName(folder)!, "Beside")));
            Assert.Equal(["Probe.cs"], Directory.GetFiles(Path.Combine(folder, "Helpers")).Select(file => Path.GetFileName(file)));

            // A name that is taken or missing is refused as such.
            await Expect(HttpStatusCode.UnprocessableEntity, "file/new", new { path = "Helpers/Probe.cs", content = "// again" });
            await Expect(HttpStatusCode.UnprocessableEntity, "folder", new { path = "Helpers" });
            await Expect(HttpStatusCode.NotFound, "file", new { path = "Missing.cs", content = "// missing" });
            await Expect(HttpStatusCode.NotFound, "delete", new { path = "Missing.cs" });
            await Expect(HttpStatusCode.NotFound, "rename", new { from = "Missing.cs", to = "Found.cs" });
            await ExpectRead(HttpStatusCode.NotFound, "Missing.cs");

            // An ordinary file is saved, moved and deleted, and the procedure beside it keeps working.
            const string edited = "public static class Probe { public const int Value = 2; }";
            await Expect(HttpStatusCode.OK, "file", new { path = "Helpers/Probe.cs", content = edited });
            await Expect(HttpStatusCode.OK, "folder", new { path = "Moved" });
            await Expect(HttpStatusCode.OK, "rename", new { from = "Helpers/Probe.cs", to = "Moved/Probe.cs" });
            Assert.Equal(edited, await File.ReadAllTextAsync(Path.Combine(folder, "Moved", "Probe.cs")));
            await Expect(HttpStatusCode.OK, "rename", new { from = "Moved", to = "Kept" });
            await Expect(HttpStatusCode.OK, "delete", new { path = "Kept/Probe.cs" });
            await Expect(HttpStatusCode.OK, "delete", new { path = "Kept" });
            Assert.False(Directory.Exists(Path.Combine(folder, "Kept")));
            Assert.Equal(code, await File.ReadAllTextAsync(owned));
            state = await admin.GetFromJsonAsync<JsonElement>(root + "procedures");
            Assert.Equal("Ready", Assert.Single(state.GetProperty("entries").EnumerateArray()).GetProperty("state").GetString());

            // With a registry it cannot read, the editor cannot tell which files procedures own, so it changes none.
            await File.WriteAllTextAsync(Path.Combine(app.Environment.ContentRootPath, "App_Data", "AppBlocks", "procedures.json"), "{");
            await Expect(HttpStatusCode.Conflict, "file/new", new { path = "Late.cs", content = "public static class Late { }" }, "Repair procedures.json");
            await Expect(HttpStatusCode.Conflict, "delete", new { path = "Procedures/Lookup.cs" }, "Repair procedures.json");
            Assert.False(File.Exists(Path.Combine(folder, "Late.cs")));
            Assert.Equal(code, await File.ReadAllTextAsync(owned));
        }
        finally { await app.StopAsync(); }
    }
}
