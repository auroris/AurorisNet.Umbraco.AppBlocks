using AurorisNet.AppBlocks.Testing;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AurorisNet.AppBlocks.Connections;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Actions;
using Umbraco.Cms.Core.Configuration.Models;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Sync;
using Umbraco.Extensions;
using AurorisNet.AppBlocks.DocumentOutput;
using AurorisNet.AppBlocks.DataSources;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Strings;

namespace AurorisNet.AppBlocks.Documents.Tests;

[Collection("Standalone Umbraco")]
public sealed class StandaloneSiteTests
{
    [Fact]
    public async Task Plain_Umbraco_installs_documents_and_serves_authorized_inline_html_and_admin_settings()
    {
        var root = SiteDiagnostics.CreateTempSubdirectory("documents-site-").FullName;
        Directory.CreateDirectory(Path.Combine(root, "wwwroot"));
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions {
            ApplicationName = typeof(StandaloneSiteTests).Assembly.GetName().Name, ContentRootPath = root, EnvironmentName = "Development",
        });
        builder.WebHost.UseSetting(WebHostDefaults.StaticWebAssetsKey,
            Path.Combine(AppContext.BaseDirectory, typeof(StandaloneSiteTests).Assembly.GetName().Name + ".staticwebassets.runtime.json"))
            .UseStaticWebAssets().UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        const string password = "Documents!Test5278";
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> {
            // This standalone host exercises applications that grant website access to backoffice groups.
            ["AppBlocks:WebsiteIdentity:IncludeBackOfficeUsers"] = "true",
            ["ConnectionStrings:umbracoDbDSN"] = AurorisNet.AppBlocks.Testing.UmbracoTestSupport.SqliteConnectionString(Path.Combine(root, "umbraco.db")),
            ["ConnectionStrings:umbracoDbDSN_ProviderName"] = "Microsoft.Data.Sqlite",
            ["Umbraco:CMS:Global:Id"] = Guid.NewGuid().ToString(), ["Umbraco:CMS:Global:UseHttps"] = "false",
            ["Umbraco:CMS:ModelsBuilder:ModelsMode"] = "Nothing",
            // Keeps Umbraco's background jobs from writing to the SQLite database during a test, which can stall a request.
            ["Umbraco:CMS:DistributedJobs:Delay"] = "01:00:00",
            ["Umbraco:CMS:Global:DatabaseServerMessenger:TimeBetweenSyncOperations"] = "01:00:00",
            ["Umbraco:CMS:Global:DatabaseServerRegistrar:WaitTimeBetweenCalls"] = "01:00:00",
            ["Umbraco:CMS:TypeFinder:AdditionalAssemblyExclusionEntries:0"] = "xunit.",
            ["Umbraco:CMS:Unattended:InstallUnattended"] = "true", ["Umbraco:CMS:Unattended:UpgradeUnattended"] = "true",
            ["Umbraco:CMS:Unattended:UnattendedUserName"] = "Documents test",
            ["Umbraco:CMS:Unattended:UnattendedUserEmail"] = "documents@example.test",
            ["Umbraco:CMS:Unattended:UnattendedUserPassword"] = password,
            ["AppBlocks:Documents:Pressroom:Url"] = "https://configured.example/",
        });
        builder.Services.Configure<InstallDefaultDataSettings>(Constants.Configuration.NamedOptions.InstallDefaultData.Languages,
            settings => { settings.InstallData = InstallDefaultDataOption.Values; settings.Values = new HashSet<string> { "en" }; });
        // Use only standard Umbraco startup: the installed package's composer must do the rest.
        builder.CreateUmbracoBuilder().AddBackOffice().AddWebsite().AddComposers().Build();
        SiteDiagnostics.Configure(builder);
        var applicationRule = new ApplicationRule();
        builder.Services.AddSingleton<IDataSourcePolicy>(applicationRule);
        builder.Services.Replace(ServiceDescriptor.Singleton<IServerRoleAccessor, SingleServerRoleAccessor>());
        await using var app = builder.Build();
        var printSubmissions = 0;
        try
        {
            await app.BootUmbracoAsync();
            app.UseUmbraco().WithMiddleware(u => { u.UseBackOffice(); u.UseWebsite(); })
                .WithEndpoints(u => { u.UseBackOfficeEndpoints(); u.UseWebsiteEndpoints(); });
            app.MapGet("/test-pressroom/v1/printers", (HttpContext http) =>
                http.Request.Headers["X-Api-Key"] == "test-printer-key" ? Results.Json(new { printers = new[] { "office", "reception" } }) : Results.Unauthorized());
            app.MapPost("/test-pressroom/v1/render", (HttpContext http) => {
                printSubmissions++;
                return Results.Json(new { jobId = "test-job", printer = "office", status = "submitted", pageCount = 1 }, statusCode: 202);
            });
            await app.StartAsync();
            var upgrade = app.Services.GetServices<IHostedService>().OfType<BackgroundService>()
                .Single(service => service.GetType().Name == "UnattendedUpgradeBackgroundService");
            if (upgrade.ExecuteTask is { } task) await task.WaitAsync(TimeSpan.FromSeconds(90));
            var runtime = app.Services.GetRequiredService<IRuntimeState>();
            Assert.True(runtime.Level == RuntimeLevel.Run, runtime.BootFailedException?.ToString() ?? runtime.Level.ToString());
            await SchemaInstallationChecks.VerifyAsync(app.Services);
            var address = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
            using var anonymous = SiteDiagnostics.CreateClient(address);
            using var admin = await Administrator(address, password);

            const string guideUrl = "/umbraco/management/api/v1/appblocks/guide";
            using var anonymousGuide = await anonymous.GetAsync(guideUrl);
            Assert.False(anonymousGuide.IsSuccessStatusCode);
            using var guide = await admin.GetAsync(guideUrl);
            Assert.True(guide.IsSuccessStatusCode);
            Assert.Equal("text/markdown", guide.Content.Headers.ContentType?.MediaType);
            var guideText = await guide.Content.ReadAsStringAsync();
            Assert.Contains("# Business rules for AppBlocks forms", guideText);
            Assert.Contains("using AurorisNet.AppBlocks.Forms;", guideText);
            Assert.DoesNotContain("using UmbracoAppHost.", guideText);

            var settingsUrl = "/umbraco/management/api/v1/appblocks/documents/settings";
            var unauthorized = await anonymous.GetAsync(settingsUrl);
            Assert.False(unauthorized.IsSuccessStatusCode);
            var before = await admin.GetFromJsonAsync<PressroomConfigurationList>(settingsUrl);
            Assert.Single(before!.Configurations);
            using var saved = await admin.PostAsJsonAsync("/umbraco/management/api/v1/appblocks/documents/configurations",
                new SavePressroomConfiguration(null, "Another PDF", "https://another.example/", ApiKey: "secret-value"));
            var savedText = await saved.Content.ReadAsStringAsync();
            Assert.True(saved.IsSuccessStatusCode, savedText);
            Assert.DoesNotContain("secret-value", savedText);
            var current = await admin.GetFromJsonAsync<PressroomConfigurationList>(settingsUrl);
            Assert.Equal(2, current!.Configurations.Count);
            Assert.True(current.Configurations.Single(c => c.Name == "Another PDF").HasApiKey);
            foreach (var item in current.Configurations)
            {
                using var removed = await admin.DeleteAsync("/umbraco/management/api/v1/appblocks/documents/configurations/" + item.Id);
                Assert.True(removed.IsSuccessStatusCode);
            }
            Assert.Empty(app.Services.GetRequiredService<IDocumentOutputService>().GetDestinations());
            var pressroom = new Uri(address, "/test-pressroom/").ToString();
            using var discovery = await admin.PostAsJsonAsync("/umbraco/management/api/v1/appblocks/documents/printers",
                new DiscoverPressroomPrinters(null, pressroom, "test-printer-key"));
            Assert.True(discovery.IsSuccessStatusCode, await discovery.Content.ReadAsStringAsync());
            Assert.Equal(new[] { "office", "reception" }, (await discovery.Content.ReadFromJsonAsync<PressroomPrinterList>())!.Printers);
            using var invalidPrinter = await admin.PostAsJsonAsync("/umbraco/management/api/v1/appblocks/documents/configurations",
                new SavePressroomConfiguration(null, "Missing printer", pressroom, "printer:missing", "test-printer-key"));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, invalidPrinter.StatusCode);
            using var savedPrinter = await admin.PostAsJsonAsync("/umbraco/management/api/v1/appblocks/documents/configurations",
                new SavePressroomConfiguration(null, "Office printer", pressroom, "printer:office", "test-printer-key"));
            Assert.True(savedPrinter.IsSuccessStatusCode, await savedPrinter.Content.ReadAsStringAsync());
            Assert.Equal(0, printSubmissions); // Discovery and configuration never print a document.
            using (var auditScope = app.Services.CreateScope())
            {
                var changes = (await auditScope.ServiceProvider.GetRequiredService<IAuditService>().GetItemsAsync(0, 200)).Items.Where(item => item.EntityType == "AppBlocks Documents").ToArray();
                Assert.Equal(4, changes.Length); // Two saves and two deletions. The refused printer changed nothing.
                Assert.All(changes, item => Assert.Equal(-1, item.UserId));
                Assert.Contains(changes, item => item.Comment == "Saved the Pressroom configuration \"Another PDF\" (pdf at https://another.example/) with a new API key");
                Assert.Contains(changes, item => item.Comment == "Deleted the Pressroom configuration \"Another PDF\"");
                Assert.DoesNotContain(changes, item => item.Comment!.Contains("secret-value", StringComparison.Ordinal) || item.Comment.Contains("test-printer-key", StringComparison.Ordinal));
            }
            var gateway = app.Services.GetRequiredService<IDocumentOutputService>();
            var destination = Assert.Single(gateway.GetDestinations());
            using var submitted = await gateway.SubmitAsync(destination.Id, new("<html>Test document</html>"));
            Assert.Equal("test-job", Assert.IsType<DocumentPrintResult>(submitted).JobId);
            Assert.Equal(1, printSubmissions);
            var manifest = await admin.GetStringAsync("/App_Plugins/AppBlocks.Documents/umbraco-package.json");
            Assert.Contains("workspaceView", manifest);
            Assert.Contains("AppBlocks.Workspace", manifest);
            Assert.Contains("Pressroom URL", await admin.GetStringAsync("/App_Plugins/AppBlocks.Documents/settings.js"));
            Assert.Contains("@page", await admin.GetStringAsync("/App_Plugins/AppBlocks.Documents/print.css"));

            Guid key;
            using (var scope = app.Services.CreateScope())
            {
                var services = scope.ServiceProvider;
                var types = services.GetRequiredService<IContentTypeService>();
                Assert.NotNull(types.Get("paperReport"));
                Assert.Null(types.Get("appReport")); // The Interactive Reports companion is not installed here.
                var connections = services.GetRequiredService<ConnectionCatalog>();
                await using var connection = connections.Openable("UmbracoDb");
                await connection.OpenAsync();
                using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE DocumentTestRows (id INTEGER PRIMARY KEY, title TEXT); INSERT INTO DocumentTestRows VALUES (1, 'A standalone document');";
                await command.ExecuteNonQueryAsync();
                var templates = services.GetRequiredService<ITemplateService>();
                var view = await System.IO.File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Views", "DocumentTest.cshtml"));
                var created = await templates.CreateAsync("Document test", "DocumentTest", view, Constants.Security.SuperUserKey);
                Assert.True(created.Success, created.Result.ToString());
                var template = await templates.GetAsync("DocumentTest");
                var contents = services.GetRequiredService<IContentService>();
#pragma warning disable CS0618
                var sources = contents.Create("Data sources", -1, "dataSources");
                Save(sources);
                var source = contents.Create("Document rows", sources.Id, "sqlDataSource");
                source.SetValue("alias", "document.rows"); source.SetValue("connection", "UmbracoDb");
                source.SetValue("access", "Public");
                source.SetValue("source", "DocumentTestRows"); source.SetValue("keyColumns", "id"); Save(source);
                var document = contents.Create("Document test", -1, "paperReport");
                document.TemplateId = template!.Id;
                document.SetValue("dataSource", source.Key.ToString()); Save(document);
                key = document.Key;
                void Save(IContent content)
                {
                    Assert.True(contents.Save(content).Success);
                    var published = contents.Publish(content, ["*"]);
                    Assert.True(published.Success, string.Join("; ", published.EventMessages?.GetAll().Select(m => m.Message) ?? []));
                }
#pragma warning restore CS0618
            }
            // The Testing package's client drives the route as a site's own tests would: for the caller it is given, with the
            // query it is given, and only for a Paper report node.
            var paperReports = new PaperReportsClient(admin, "");
            using var denied = await new PaperReportsClient(anonymous, "").DownloadAsync(key);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            Assert.Equal("/api/paper-reports/" + key, denied.RequestMessage!.RequestUri!.PathAndQuery);
            using var asHtml = await paperReports.DownloadAsync(key, "?format=html");
            Assert.Equal(HttpStatusCode.OK, asHtml.StatusCode);
            Assert.Equal("/api/paper-reports/" + key + "?format=html", asHtml.RequestMessage!.RequestUri!.PathAndQuery);
            Assert.Contains("<h1>A standalone document</h1>", await asHtml.Content.ReadAsStringAsync());
            using var noSuchReport = await paperReports.DownloadAsync(Guid.NewGuid(), "format=html");
            Assert.Equal(HttpStatusCode.NotFound, noSuchReport.StatusCode);
            using var documentResponse = await paperReports.DownloadAsync(key);
            var html = await documentResponse.Content.ReadAsStringAsync();
            Assert.True(documentResponse.IsSuccessStatusCode, html);
            Assert.Equal("text/html", documentResponse.Content.Headers.ContentType?.MediaType);
            Assert.Equal("inline", documentResponse.Content.Headers.ContentDisposition?.DispositionType);
            Assert.Contains("<h1>A standalone document</h1>", html);
            Assert.Contains("@page", html);
            Assert.DoesNotContain("<link", html);
            Assert.True(documentResponse.Headers.CacheControl?.NoStore);
            // The page holds database values on the site's own origin, so it is served where no script in it can run.
            var policy = Assert.Single(documentResponse.Headers.GetValues("Content-Security-Policy")).Split(';').Select(directive => directive.Trim()).ToArray();
            Assert.Contains("sandbox", policy);
            Assert.Contains("default-src 'none'", policy);
            Assert.Equal("nosniff", Assert.Single(documentResponse.Headers.GetValues("X-Content-Type-Options")));
            Assert.Equal(1, printSubmissions); // Loading the template document still did not print.

            // A real non-administrator backoffice User reaches application code.
            using var accountScope = app.Services.CreateScope();
            var users = accountScope.ServiceProvider.GetRequiredService<IUserService>();
            const string editorEmail = "document.editor@example.test";
            var editorCreated = await users.CreateAsync(Constants.Security.SuperUserKey, new UserCreateModel {
                UserName = editorEmail, Email = editorEmail, Name = "Document editor", Kind = UserKind.Default,
                UserGroupKeys = new HashSet<Guid> { Constants.Security.EditorGroupKey },
            }, approveUser: true);
            Assert.True(editorCreated.Success, editorCreated.Status.ToString());
            var manager = accountScope.ServiceProvider.GetRequiredService<IBackOfficeUserManager>();
            var identity = (await manager.FindByIdAsync(editorCreated.Result.CreatedUser!.Key.ToString()))!;
            var reset = await manager.ChangePasswordWithResetAsync(identity.Id, await manager.GeneratePasswordResetTokenAsync(identity), password);
            Assert.True(reset.Succeeded);
            using var editor = await Administrator(address, password, editorEmail);
            using var editorDocument = await editor.GetAsync("/api/paper-reports/" + key);
            Assert.Equal(HttpStatusCode.OK, editorDocument.StatusCode);
            Assert.True(applicationRule.LastAccount!.IsBackOfficeUser);
            Assert.True(applicationRule.LastAccount.CanEditPage);
            Assert.True(applicationRule.LastAccount.IsInUserGroup("editor"));
            Assert.False(applicationRule.LastAccount.IsInUserGroup("admin"));

            // The application can choose all Users, only one User Group, or Members only.
            applicationRule.Allow = account => account.IsBackOfficeUser;
            Assert.Equal(HttpStatusCode.OK, (await editor.GetAsync("/api/paper-reports/" + key)).StatusCode);
            applicationRule.Allow = account => account.IsInUserGroup("admin");
            Assert.Equal(HttpStatusCode.Forbidden, (await editor.GetAsync("/api/paper-reports/" + key)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/paper-reports/" + key)).StatusCode);
            applicationRule.Allow = account => account.IsMember;
            Assert.Equal(HttpStatusCode.Forbidden, (await editor.GetAsync("/api/paper-reports/" + key)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync("/api/paper-reports/" + key)).StatusCode);

            // What a User may do to the page is a fact the application reads, not access to it. Editors and
            // Administrators may update this page; a group that may only browse may not.
            applicationRule.Allow = _ => true;
            var groups = accountScope.ServiceProvider.GetRequiredService<IUserGroupService>();
            var viewers = new UserGroup(accountScope.ServiceProvider.GetRequiredService<IShortStringHelper>()) {
                Alias = "documentViewers", Name = "Document viewers", Permissions = new HashSet<string> { ActionBrowse.ActionLetter },
            };
            viewers.AddAllowedSection(Constants.Applications.Content);
            viewers.AddAllowedSection(Constants.Applications.Settings);
            var viewersCreated = await groups.CreateAsync(viewers, Constants.Security.SuperUserKey, []);
            Assert.True(viewersCreated.Success, viewersCreated.Status.ToString());
            const string viewerEmail = "document.viewer@example.test";
            var viewerCreated = await users.CreateAsync(Constants.Security.SuperUserKey, new UserCreateModel {
                UserName = viewerEmail, Email = viewerEmail, Name = "Document viewer", Kind = UserKind.Default,
                UserGroupKeys = new HashSet<Guid> { viewersCreated.Result.Key },
            }, approveUser: true);
            Assert.True(viewerCreated.Success, viewerCreated.Status.ToString());
            var viewerIdentity = (await manager.FindByIdAsync(viewerCreated.Result.CreatedUser!.Key.ToString()))!;
            Assert.True((await manager.ChangePasswordWithResetAsync(viewerIdentity.Id, await manager.GeneratePasswordResetTokenAsync(viewerIdentity), password)).Succeeded);
            using var viewer = await Administrator(address, password, viewerEmail);

            // The service settings hold the Pressroom address and its key. An Editor has no Settings section, and a User who
            // has it but is no AppBlocks administrator is refused all the same; neither reads nor changes them.
            const string documentsApi = "/umbraco/management/api/v1/appblocks/documents/";
            var configured = Assert.Single((await admin.GetFromJsonAsync<PressroomConfigurationList>(settingsUrl))!.Configurations);
            foreach (var user in new[] { editor, viewer })
            {
                Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync(settingsUrl)).StatusCode);
                Assert.Equal(HttpStatusCode.Forbidden, (await user.PostAsJsonAsync(documentsApi + "configurations",
                    new SavePressroomConfiguration(null, "Someone else's", "https://elsewhere.example/"))).StatusCode);
                Assert.Equal(HttpStatusCode.Forbidden, (await user.PostAsJsonAsync(documentsApi + "printers",
                    new DiscoverPressroomPrinters(null, pressroom, "test-printer-key"))).StatusCode);
                Assert.Equal(HttpStatusCode.Forbidden, (await user.DeleteAsync(documentsApi + "configurations/" + configured.Id)).StatusCode);
            }
            Assert.Equal(configured.Id, Assert.Single((await admin.GetFromJsonAsync<PressroomConfigurationList>(settingsUrl))!.Configurations).Id);
            Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync("/api/paper-reports/" + key)).StatusCode);
            Assert.False(applicationRule.LastAccount!.CanEditPage);
            Assert.False(applicationRule.LastAccount.CanPublishPage);
            Assert.False(applicationRule.LastAccount.CanDeletePage);
            applicationRule.Allow = account => account.CanEditPage;
            Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/paper-reports/" + key)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await editor.GetAsync("/api/paper-reports/" + key)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/paper-reports/" + key)).StatusCode);
            Assert.True(applicationRule.LastAccount!.CanPublishPage);
            Assert.True(applicationRule.LastAccount.CanDeletePage);
            Assert.True(applicationRule.LastAccount.BackOfficeUser!.CanPublishPage);
            Assert.True(applicationRule.LastAccount.BackOfficeUser.CanDeletePage);
            applicationRule.Allow = account => account.CanPublishPage && account.CanDeletePage;
            Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/paper-reports/" + key)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/paper-reports/" + key)).StatusCode);
            applicationRule.Allow = _ => true;
            var reportContent = accountScope.ServiceProvider.GetRequiredService<IContentService>().GetById(key)!;
            var publicAccess = accountScope.ServiceProvider.GetRequiredService<IPublicAccessService>();
            publicAccess.Save(new PublicAccessEntry(reportContent, reportContent, reportContent, []));
            Assert.True(publicAccess.IsProtected(reportContent.Path).Success);
            // Umbraco's Public Access protects the page for Members and refuses every backoffice User here, whatever
            // they may edit, because this site registers no IProtectedPageAdmission to admit anyone it refuses.
            Assert.Equal(HttpStatusCode.Forbidden, (await editor.GetAsync("/api/paper-reports/" + key)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync("/api/paper-reports/" + key)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/paper-reports/" + key)).StatusCode);
        }
        finally { await app.StopAsync(); }
    }

    private sealed class ApplicationRule : IDataSourcePolicy
    {
        public Func<DataSourceUser, bool> Allow { get; set; } = _ => true;
        public DataSourceUser? LastAccount { get; private set; }
        public ValueTask<bool> IsAllowedAsync(DataSourceRequest request, CancellationToken ct) {
            LastAccount = request.User;
            return ValueTask.FromResult(Allow(request.User));
        }
    }

    private static async Task<HttpClient> Administrator(Uri address, string password, string username = "documents@example.test")
    {
        var client = SiteDiagnostics.CreateClient(address, new HttpClientHandler { AllowAutoRedirect = false });
        const string security = "/umbraco/management/api/v1/security/back-office";
        using var login = await client.PostAsJsonAsync(security + "/login", new { username, password });
        Assert.True(login.IsSuccessStatusCode, "Test backoffice User sign-in failed: " + login.StatusCode);
        var verifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var redirect = new Uri(address, "/umbraco/oauth_complete").ToString();
        using var authorize = await client.GetAsync(QueryHelpers.AddQueryString(security + "/authorize", new Dictionary<string, string?> {
            ["client_id"] = "umbraco-back-office", ["response_type"] = "code", ["redirect_uri"] = redirect,
            ["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))), ["code_challenge_method"] = "S256", ["state"] = "documents-tests",
        }));
        Assert.Equal(HttpStatusCode.Redirect, authorize.StatusCode);
        var code = QueryHelpers.ParseQuery(authorize.Headers.Location!.Query)["code"].ToString();
        using var token = await client.PostAsync(security + "/token", new FormUrlEncodedContent(new Dictionary<string, string> {
            ["grant_type"] = "authorization_code", ["client_id"] = "umbraco-back-office", ["redirect_uri"] = redirect, ["code"] = code, ["code_verifier"] = verifier,
        }));
        Assert.True(token.IsSuccessStatusCode, "Test management token request failed: " + token.StatusCode);
        using var response = JsonDocument.Parse(await token.Content.ReadAsStringAsync());
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", response.RootElement.GetProperty("access_token").GetString());
        return client;
    }
}

[Trait("Category", "Site")]
[CollectionDefinition("Standalone Umbraco", DisableParallelization = true)]
public sealed class StandaloneUmbracoCollection;
