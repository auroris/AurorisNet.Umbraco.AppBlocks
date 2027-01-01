using System.Security.Claims;
using System.Text;
using AurorisNet.AppBlocks.Attachments;
using AurorisNet.AppBlocks.Authentication;
using AurorisNet.AppBlocks.Databases;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core.DependencyInjection;
using Umbraco.Cms.Core.HealthChecks;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>
/// Removed files past Attachments:RetentionDays on the Application blocks health check, and its purge button: counted and purged
/// through the store the management API's purge uses, by an AppBlocks administrator only, and never on a site whose upload
/// tables do not exist yet, which the check leaves without them.
/// </summary>
public sealed class AttachmentRetentionHealthTests
{
    private const string Label = "Removed attachments:";

    [Fact]
    public async Task Opening_the_check_on_a_site_without_the_upload_tables_leaves_them_absent_and_offers_nothing()
    {
        var root = SiteDiagnostics.CreateTempSubdirectory("attachment-health-").FullName;
        var ct = TestContext.Current.CancellationToken;
        try
        {
            // First no database file at all, then a database with tables of its own but not the upload tables.
            var file = Path.Combine(root, "files.db");
            var connectionString = $"Data Source={file};Pooling=False";
            await using (var site = Site("UnusedFilesDb", connectionString, administrator: true))
            {
                var line = Line(await site.Check.GetStatusAsync());
                Assert.Equal(StatusResultType.Info, line.ResultType);
                Assert.Contains("Nothing to purge", line.Message);
                Assert.Empty(line.Actions ?? []);
                // Even a purge sent by hand creates nothing.
                var purge = await site.Check.ExecuteActionAsync(Purge(site));
                Assert.Contains("Nothing to purge", purge.Message);
            }
            Assert.False(File.Exists(file));

            await using (var connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync(ct);
                await using var create = connection.CreateCommand();
                create.CommandText = "CREATE TABLE ORDERS (ID INTEGER PRIMARY KEY)";
                await create.ExecuteNonQueryAsync(ct);
            }
            await using (var site = Site("UnusedFilesDb", connectionString, administrator: true))
            {
                Assert.Equal(StatusResultType.Info, Line(await site.Check.GetStatusAsync()).ResultType);
                await site.Check.ExecuteActionAsync(Purge(site));
            }
            Assert.Equal(["ORDERS"], await Tables(connectionString, ct));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Removed_files_past_retention_are_counted_and_an_administrator_can_purge_them()
    {
        var root = SiteDiagnostics.CreateTempSubdirectory("attachment-health-").FullName;
        var connectionString = $"Data Source={Path.Combine(root, "files.db")};Pooling=False";
        var ct = TestContext.Current.CancellationToken;
        try
        {
            var owner = new AttachmentOwner("orders", "7");
            await using (var setup = Site("FilesDb", connectionString, administrator: true))
            {
                await using var scope = setup.Provider.CreateAsyncScope();
                var store = scope.ServiceProvider.GetRequiredService<AttachmentStore>();
                async Task<AttachmentItem> Add(string name, string text) => await store.AddAsync(owner, new(name, "text/plain", Encoding.UTF8.GetBytes(text)), null, null, null, "member:1", ct);
                var first = await Add("a.txt", "aaa");
                var second = await Add("b.txt", "bbbbb");
                await Add("c.txt", "cc");
                await store.RemoveAsync(owner, first.Id, "member:1", ct);
                await store.RemoveAsync(owner, second.Id, "member:1", ct);

                // Removed today: within the retention, so the check is ready and offers nothing.
                var ready = Line(await setup.Check.GetStatusAsync());
                Assert.Equal((StatusResultType.Success, "Removed attachments: ready."), (ready.ResultType, ready.Message));
            }
            await Run(connectionString, "UPDATE APP_ATTACHMENT_LINK SET REMOVED_AT = @old WHERE REMOVED_AT IS NOT NULL", DateTime.UtcNow.AddDays(-31), ct);

            await using (var editor = Site("FilesDb", connectionString, administrator: false))
            {
                var due = Line(await editor.Check.GetStatusAsync());
                Assert.Equal(StatusResultType.Warning, due.ResultType);
                Assert.Contains("Attachments:RetentionDays", due.Message);
                Assert.Contains("2 files, 8 bytes, in 2 removed links", due.Message);
                var action = Assert.Single(due.Actions);
                Assert.Equal("Purge removed files", action.Name);
                var refused = await editor.Check.ExecuteActionAsync(action);
                Assert.Equal(StatusResultType.Error, refused.ResultType);
                Assert.Equal(3L, await Count(connectionString, ct));
            }

            await using var admin = Site("FilesDb", connectionString, administrator: true);
            var offered = Assert.Single(Line(await admin.Check.GetStatusAsync()).Actions);
            var purged = await admin.Check.ExecuteActionAsync(offered);
            Assert.Equal(StatusResultType.Success, purged.ResultType);
            Assert.Contains("Purged 2 files, 8 bytes, in 2 removed links", purged.Message);
            Assert.Equal(["AppBlocks attachments: Purged 2 file(s), 8 bytes, in 2 link(s) removed more than 30 day(s) before"], admin.Audit);
            Assert.Equal(1L, await Count(connectionString, ct));
            Assert.Equal("Removed attachments: ready.", Line(await admin.Check.GetStatusAsync()).Message);
            Assert.Contains("nothing was purged", (await admin.Check.ExecuteActionAsync(offered)).Message);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task An_Attachments_Connection_that_names_no_connection_is_an_error_naming_the_setting()
    {
        var root = SiteDiagnostics.CreateTempSubdirectory("attachment-health-").FullName;
        try
        {
            await using var site = Site("FilesDb", $"Data Source={Path.Combine(root, "files.db")};Pooling=False", administrator: true, configured: "NoSuchDb");
            var statuses = (await site.Check.GetStatusAsync()).ToArray();
            var uploads = Assert.Single(statuses, status => status.Message.StartsWith("File uploads:", StringComparison.Ordinal));
            Assert.Equal(StatusResultType.Error, uploads.ResultType);
            Assert.Contains("Attachments:Connection names NoSuchDb", uploads.Message);
            Assert.Equal(StatusResultType.Info, Line(statuses).ResultType);
            Assert.Empty(Directory.GetFiles(root));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static HealthCheckStatus Line(IEnumerable<HealthCheckStatus> statuses)
        => Assert.Single(statuses, status => status.Message.StartsWith(Label, StringComparison.Ordinal));

    /// <summary>The purge as the screen would send it, though the check offered no button.</summary>
    private static HealthCheckAction Purge(Fixture site)
    {
        using var scope = site.Provider.CreateScope();
        Assert.Single(scope.ServiceProvider.GetServices<IAppBlocksHealthContributor>().OfType<AttachmentRetentionHealthContributor>());
        // The health check's alias for a contributor's action: the contributor's type, a slash, and the contributor's own alias.
        return new($"{typeof(AttachmentRetentionHealthContributor).FullName}/{AttachmentRetentionHealthContributor.PurgeAlias}", site.Check.Id);
    }

    private static Fixture Site(string name, string connectionString, bool administrator, string? configured = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Attachments:Connection"] = configured ?? name }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddTestConnections(connections => connections.AddConnection(name, _ => new SqliteConnection(connectionString)));
        var builder = TestStubs.Stub<IUmbracoBuilder>((method, _) => method.Name == "get_Services"
            ? services : throw new NotImplementedException(method.Name));
        builder.AddAttachments(configuration);
        services.AddAuthorizationCore(options => options.AddPolicy(AppBlocksAuthorization.AdministratorPolicy, policy => policy.RequireClaim("administrator")));
        var user = new ClaimsPrincipal(new ClaimsIdentity(administrator ? [new Claim("administrator", "yes")] : [], "Test"));
        var audit = new List<string>();
        services.AddSingleton(TestStubs.Stub<Umbraco.Cms.Core.Services.IAuditService>((_, arguments) => {
            audit.Add($"{arguments![3]}: {arguments[4]}");
            return Task.FromResult(Umbraco.Cms.Core.Attempt.Succeed(Umbraco.Cms.Core.Services.OperationStatus.AuditLogOperationStatus.Success));
        }));
        var signedIn = TestStubs.Stub<Umbraco.Cms.Core.Models.Membership.IUser>((_, _) => Guid.NewGuid());
        var security = TestStubs.Stub<Umbraco.Cms.Core.Security.IBackOfficeSecurity>((_, _) => signedIn);
        services.AddSingleton(TestStubs.Stub<Umbraco.Cms.Core.Security.IBackOfficeSecurityAccessor>((_, _) => security));
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext { User = user };
        services.AddSingleton<Microsoft.AspNetCore.Http.IHttpContextAccessor>(new Microsoft.AspNetCore.Http.HttpContextAccessor { HttpContext = http });
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        http.RequestServices = provider;
        return new(provider, new AppBlocksHealthCheck(provider.GetRequiredService<IServiceScopeFactory>()), audit);
    }

    private sealed record Fixture(ServiceProvider Provider, AppBlocksHealthCheck Check, List<string> Audit) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Provider.DisposeAsync();
    }

    private static async Task Run(string connectionString, string sql, DateTime old, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("@old", old);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task<long> Count(string connectionString, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM APP_ATTACHMENT";
        return (long)(await command.ExecuteScalarAsync(ct))!;
    }

    private static async Task<List<string>> Tables(string connectionString, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name";
        await using var reader = await command.ExecuteReaderAsync(ct);
        var names = new List<string>();
        while (await reader.ReadAsync(ct)) names.Add(reader.GetString(0));
        return names;
    }
}
