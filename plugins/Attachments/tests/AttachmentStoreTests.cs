using AurorisNet.AppBlocks.Connections;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using AurorisNet.AppBlocks.Attachments;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>The attachment tables and the store over them, on SQLite and on SQL Server Express LocalDB where it is installed.</summary>
public sealed class AttachmentStoreTests
{
    [Fact]
    public async Task AttachmentStore_PurgeOwnerAsync_removes_owner_links_and_unreferenced_files_transactionally()
    {
        var root = SiteDiagnostics.CreateTempSubdirectory("attachments-purge-owner-").FullName;
        var file = Path.Combine(root, "files.db");
        var connectionString = $"Data Source={file};Pooling=False";
        try
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
            services.AddTestConnections(c => c.AddConnection("FilesDb", _ => new SqliteConnection(connectionString)));
            await using var provider = services.BuildServiceProvider();
            var store = new AttachmentStore(provider.GetRequiredService<IApplicationConnectionFactory>(),
                Options.Create(new AttachmentSettings { Connection = "FilesDb" }), NullLogger<AttachmentStore>.Instance);

            var ownerA = new AttachmentOwner("requests", "10");
            var ownerASub = new AttachmentOwner("requests.lines", "10");
            var ownerB = new AttachmentOwner("requests", "20");
            await store.AddAsync(ownerA, new("a1.txt", "text/plain", Encoding.UTF8.GetBytes("alpha")), null, null, null, "u1", default);
            await store.AddAsync(ownerASub, new("a2.txt", "text/plain", Encoding.UTF8.GetBytes("beta")), null, null, null, "u1", default);
            var kept = await store.AddAsync(ownerB, new("b1.txt", "text/plain", Encoding.UTF8.GetBytes("gamma")), null, null, null, "u2", default);

            await using (var connection = await store.OpenConnectionAsync(default))
            {
                await using (var tx = await connection.BeginTransactionAsync(default))
                {
                    var rolled = await AttachmentStore.PurgeOwnerAsync(connection, tx, ["requests", "requests.lines"], "10", default);
                    Assert.Equal(new AttachmentPurge(2, 2, "alpha".Length + "beta".Length), rolled);
                    await tx.RollbackAsync(default);
                }
                Assert.Single(await store.ListAsync(ownerA, default));
                Assert.Single(await store.ListAsync(ownerASub, default));

                await using (var tx = await connection.BeginTransactionAsync(default))
                {
                    var committed = await AttachmentStore.PurgeOwnerAsync(connection, tx, ["requests", "requests.lines"], "10", default);
                    Assert.Equal(new AttachmentPurge(2, 2, "alpha".Length + "beta".Length), committed);
                    await tx.CommitAsync(default);
                }
            }

            Assert.Empty(await store.ListAsync(ownerA, default));
            Assert.Empty(await store.ListAsync(ownerASub, default));
            Assert.Equal(kept.Id, Assert.Single(await store.ListAsync(ownerB, default)).Id);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static readonly AttachmentOwner Order = new("sample.orders", "4");
    private static readonly AttachmentOwner Other = new("sample.orders", "5");

    [Fact]
    public async Task Files_are_filed_renamed_removed_and_purged_per_owner_on_sqlite()
    {
        var file = Path.Combine(SiteDiagnostics.CreateTempSubdirectory("attachments-").FullName, "attachments.db");
        await Exercise(new SqliteConnection($"Data Source={file};Pooling=False").ConnectionString, text => new SqliteConnection(text));
    }

    [LocalDbFact]
    public async Task Files_are_filed_renamed_removed_and_purged_per_owner_on_sql_server()
    {
        const string master = @"Server=(localdb)\MSSQLLocalDB;Integrated Security=true;Connect Timeout=90;TrustServerCertificate=true";
        SiteDiagnostics.SweepLocalDb();
        var database = "att_test_" + Guid.NewGuid().ToString("N")[..12];
        await using (var connection = new SqlConnection(master)) { await connection.OpenAsync(); await using var create = connection.CreateCommand(); create.CommandText = $"CREATE DATABASE [{database}]"; await create.ExecuteNonQueryAsync(); }
        try
        {
            await using (var admin = new SqlConnection(master))
            {
                await admin.OpenAsync();
                await using var configure = admin.CreateCommand();
                configure.CommandText = $"ALTER DATABASE [{database}] SET ALLOW_SNAPSHOT_ISOLATION ON";
                await configure.ExecuteNonQueryAsync();
            }
            var connectionString = master + $";Initial Catalog={database};Pooling=false";
            await Exercise(connectionString, text => new SqlConnection(text));
            await QuotasSeeChangesAfterSqlServerSnapshotAsync(connectionString);
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await using var connection = new SqlConnection(master); await connection.OpenAsync();
            await using var drop = connection.CreateCommand(); drop.CommandText = $"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]"; await drop.ExecuteNonQueryAsync();
        }
    }

    private static async Task QuotasSeeChangesAfterSqlServerSnapshotAsync(string connectionString)
    {
        var limits = new AttachmentSettings { Connection = "FilesDb", MaxFilesPerOwner = 1 };
        var store = Store(connectionString, text => new SqlConnection(text), limits: limits);
        var saved = new AttachmentOwner("snapshot", "1");
        var pending = new AttachmentOwner("pending:snapshot", "draft");
        var upload = Upload("file.pdf", "application/pdf", "file");
        var draft = await store.AddAsync(pending, upload, null, null, null, "member", default);
        await using var connection = await store.OpenConnectionAsync(default);
        await using var snapshot = await connection.BeginTransactionAsync(System.Data.IsolationLevel.Snapshot);
        await using var before = connection.CreateCommand();
        before.Transaction = snapshot;
        before.CommandText = "SELECT COUNT(*) FROM APP_ATTACHMENT_LINK WHERE OWNER_ALIAS = 'snapshot'";
        Assert.Equal(0, Convert.ToInt32(await before.ExecuteScalarAsync()));
        await store.AddAsync(saved, upload, null, null, null, "member", default);
        Assert.Equal(0, Convert.ToInt32(await before.ExecuteScalarAsync())); // The caller still sees its original snapshot.
        await Assert.ThrowsAsync<AttachmentQuotaException>(() => AttachmentStore.AdoptAsync(connection, snapshot, pending, saved, "member", limits, default));
        await snapshot.RollbackAsync();
        Assert.Equal(draft.Id, Assert.Single(await store.ListAsync(pending, default)).Id);
        Assert.Single(await store.ListAsync(saved, default));
    }

    internal static async Task Exercise(string connectionString, Func<string, DbConnection> open)
    {
        var store = Store(connectionString, open);
        Assert.Empty(await store.ListAsync(Order, default));

        var invoice = await store.AddAsync(Order, Upload("invoice.pdf", "application/pdf", "first invoice"), "Invoice", "October", "Paid by card", "member:1", default);
        var note = await store.AddAsync(Order, Upload("note.txt", "text/plain", "a note"), null, null, null, "member:1", default);
        await store.AddAsync(Other, Upload("other.pdf", "application/pdf", "someone else's"), "Invoice", null, null, "member:2", default);
        Assert.Equal("invoice.pdf", invoice.FileName);
        Assert.Equal(Sha("first invoice"), invoice.Sha256);
        Assert.Equal(("Invoice", "October", "Paid by card"), (invoice.Purpose, invoice.Label, invoice.Notes));
        var listed = await store.ListAsync(Order, default);
        Assert.Equal([note.Id, invoice.Id], listed.Select(i => i.Id));  // newest first

        // The bytes come back for the owner, and never for another owner's key or another owner's file.
        var read = await store.ReadAsync(Order, invoice.Id, default);
        Assert.Equal("first invoice", Encoding.UTF8.GetString(read!.Bytes));
        Assert.Equal("application/pdf", read.ContentType);
        Assert.Null(await store.ReadAsync(Other, invoice.Id, default));
        var foreign = (await store.ListAsync(Other, default)).Single();
        Assert.Null(await store.ReadAsync(Order, foreign.Id, default));
        Assert.False(await store.RemoveAsync(Order, foreign.Id, "member:1", default));

        // A rename changes only the filename and link's update details, under the same owner check.
        Assert.Null(await store.RenameAsync(Order, foreign.Id, "not-mine.pdf", "member:1", default));
        var renamed = await store.RenameAsync(Order, invoice.Id, "invoice-renamed.pdf", "member:3", default);
        Assert.NotNull(renamed);
        Assert.Equal(invoice.Id, renamed.Id);
        Assert.Equal("invoice-renamed.pdf", renamed.FileName);
        Assert.Equal((invoice.Size, invoice.Sha256, invoice.Purpose, invoice.Label, invoice.Notes, invoice.UploadedBy, invoice.UploadedAt),
            (renamed.Size, renamed.Sha256, renamed.Purpose, renamed.Label, renamed.Notes, renamed.UploadedBy, renamed.UploadedAt));
        Assert.Equal("member:3", renamed.UpdatedBy);
        var renamedContent = await store.ReadAsync(Order, invoice.Id, default);
        Assert.Equal("invoice-renamed.pdf", renamedContent!.FileName);
        Assert.Equal("first invoice", Encoding.UTF8.GetString(renamedContent.Bytes));

        // A new version of a document is simply another file; nothing ties it to the first.
        var second = await store.AddAsync(Order, Upload("invoice-v2.pdf", "application/pdf", "second invoice"), "Invoice", "October (corrected)", null, "member:3", default);
        Assert.Equal([second.Id, note.Id, invoice.Id], (await store.ListAsync(Order, default)).Select(i => i.Id));
        Assert.Equal("first invoice", Encoding.UTF8.GetString((await store.ReadAsync(Order, invoice.Id, default))!.Bytes));

        // Removal hides the link; the rows stay until a purge past the retention, which deletes the link and its file.
        Assert.True(await store.RemoveAsync(Order, invoice.Id, "member:1", default));
        Assert.Equal([second.Id, note.Id], (await store.ListAsync(Order, default)).Select(i => i.Id));
        Assert.Null(await store.ReadAsync(Order, invoice.Id, default));
        Assert.Null(await store.RenameAsync(Order, invoice.Id, "removed.pdf", "member:1", default));
        Assert.False(await store.RemoveAsync(Order, invoice.Id, "member:1", default));
        Assert.Equal(4L, await Count(connectionString, open, "SELECT COUNT(*) FROM APP_ATTACHMENT"));
        // The health check's count of what a purge would delete agrees with the purge, and changes nothing.
        Assert.Equal(new AttachmentPurge(0, 0, 0), await store.PurgeableAsync(DateTime.UtcNow.AddDays(-1), default));
        Assert.Equal(new AttachmentPurge(1, 1, "first invoice".Length), await store.PurgeableAsync(DateTime.UtcNow.AddMinutes(1), default));
        Assert.Equal(4L, await Count(connectionString, open, "SELECT COUNT(*) FROM APP_ATTACHMENT"));
        var kept = await store.PurgeAsync(DateTime.UtcNow.AddDays(-1), default);
        Assert.Equal(new AttachmentPurge(0, 0, 0), kept);
        var purged = await store.PurgeAsync(DateTime.UtcNow.AddMinutes(1), default);
        Assert.Equal(new AttachmentPurge(1, 1, "first invoice".Length), purged);
        Assert.Equal(3L, await Count(connectionString, open, "SELECT COUNT(*) FROM APP_ATTACHMENT"));
        Assert.Equal([second.Id, note.Id], (await store.ListAsync(Order, default)).Select(i => i.Id));
        Assert.Equal(foreign.Id, (await store.ListAsync(Other, default)).Single().Id);

        // The schema scripts are idempotent: a second store over the same database finds everything in place.
        Assert.Equal(2, (await Store(connectionString, open).ListAsync(Order, default)).Count);

        // One writer holds its adoption open. A second store opens a separate connection to the same database.
        var limits = new AttachmentSettings { Connection = "FilesDb", MaxFilesPerOwner = 1 };
        var limited = Store(connectionString, open, limits: limits);
        var target = new AttachmentOwner("concurrent", "1");
        var pending = new AttachmentOwner("pending:concurrent", "draft");
        var file = Upload("quota.pdf", "application/pdf", "file");
        var item = await limited.AddAsync(pending, file, null, null, null, "member", default);
        await using var first = await limited.OpenConnectionAsync(default);
        await using var transaction = await first.BeginTransactionAsync();
        Assert.Equal(1, await AttachmentStore.AdoptAsync(first, transaction, pending, target, "member", limits, default));
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var otherStore = Store(connectionString, text =>
        {
            var connection = open(text);
            connection.StateChange += (_, state) => { if (state.CurrentState == System.Data.ConnectionState.Open) opened.TrySetResult(); };
            return connection;
        }, limits: limits);
        var upload = Task.Run(() => otherStore.AddAsync(target, file, null, null, null, "member", default));
        await opened.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.NotSame(upload, await Task.WhenAny(upload, Task.Delay(200)));
        await transaction.CommitAsync();
        var refusal = await Assert.ThrowsAsync<AttachmentQuotaException>(() => upload);
        Assert.False(refusal.SizeExceeded);
        Assert.Equal(item.Id, Assert.Single(await otherStore.ListAsync(target, default)).Id);
        Assert.Empty(await limited.ListAsync(pending, default));
        if (DatabaseKinds.Of(first) is DatabaseDialect.Postgres or DatabaseDialect.Oracle)
        {
            await using var snapshot = await first.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
            var problem = await Assert.ThrowsAsync<InvalidOperationException>(
                () => AttachmentStore.AdoptAsync(first, snapshot, pending, target, "member", limits, default));
            Assert.Contains("read committed", problem.Message);
            var unlimited = new AttachmentSettings { MaxFilesPerOwner = 0, MaxTotalBytesPerOwner = 0 };
            Assert.Equal(0, await AttachmentStore.AdoptAsync(first, snapshot, pending, target, "member", unlimited, default));
            await snapshot.RollbackAsync();
        }
    }

    [Fact]
    public async Task Anonymous_pending_limits_span_resources_and_submission_keys()
    {
        var file = Path.Combine(SiteDiagnostics.CreateTempSubdirectory("anonymous-pending-").FullName, "attachments.db");
        var store = Store($"Data Source={file};Pooling=False", text => new SqliteConnection(text),
            limits: new AttachmentSettings { Connection = "FilesDb", MaxFilesPerOwner = 0, MaxTotalBytesPerOwner = 0, MaxAnonymousPendingFiles = 1 });
        var visitor = new System.Security.Claims.ClaimsPrincipal();
        var first = AttachmentOwner.Pending("first", Guid.NewGuid(), visitor);
        var second = AttachmentOwner.Pending("second", Guid.NewGuid(), visitor);
        var fileData = Upload("draft.pdf", "application/pdf", "draft");
        var item = await store.AddAsync(first, fileData, null, null, null, "anonymous", default);
        Assert.True(await store.RemoveAsync(first, item.Id, "anonymous", default));
        await Assert.ThrowsAsync<AttachmentQuotaException>(() => store.AddAsync(second, fileData, null, null, null, "anonymous", default));
    }

    [Fact]
    public async Task Removed_files_count_against_what_a_record_may_store_until_they_are_purged()
    {
        var root = SiteDiagnostics.CreateTempSubdirectory("attachments-stored-").FullName;
        AttachmentStore Limited(string file, long total, long? stored) => Store($"Data Source={Path.Combine(root, file)};Pooling=False", text => new SqliteConnection(text),
            limits: new AttachmentSettings { Connection = "FilesDb", MaxTotalBytesPerOwner = total, MaxStoredBytesPerOwner = stored });
        var ten = Upload("ten.pdf", "application/pdf", "0123456789");
        async Task AddAndRemove(AttachmentStore store, AttachmentOwner owner, int times)
        {
            for (var i = 0; i < times; i++)
                Assert.True(await store.RemoveAsync(owner, (await store.AddAsync(owner, ten, null, null, null, "member:1", default)).Id, "member:1", default));
        }

        // Unset, a record may store twice what its active files may total.
        var store = Limited("default.db", 15, null);
        await AddAndRemove(store, Order, 3);
        var refused = await Assert.ThrowsAsync<AttachmentQuotaException>(() => store.AddAsync(Order, ten, null, null, null, "member:1", default));
        Assert.True(refused.SizeExceeded);
        Assert.Contains("purge removed files", refused.Message);
        // Another record has room of its own, and a purge gives this one its room back.
        await AddAndRemove(store, Other, 1);
        // Adopting files moves them under the same limit.
        var pending = AttachmentOwner.Pending(Order.Alias, Guid.NewGuid(), new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new(System.Security.Claims.ClaimTypes.NameIdentifier, "7")], "Test")));
        await store.AddAsync(pending, ten, null, null, null, "member:7", default);
        await Assert.ThrowsAsync<AttachmentQuotaException>(() => store.AdoptAsync(pending, Order, "member:7", default));
        await store.PurgeAsync(DateTime.UtcNow.AddMinutes(1), default);
        Assert.Equal(1, await store.AdoptAsync(pending, Order, "member:7", default));

        await AddAndRemove(Limited("off.db", 15, 0), Order, 5);
        await Assert.ThrowsAsync<AttachmentQuotaException>(() => AddAndRemove(Limited("set.db", 0, 10), Order, 2));
        // With no limit on active files there is none on stored ones, unless one is named.
        await AddAndRemove(Limited("none.db", 0, null), Order, 5);
    }

    [Fact]
    public async Task What_the_block_tells_a_visitor_is_in_the_pages_language()
    {
        using var services = new ServiceCollection().AddSingleton(new AurorisNet.AppBlocks.Blocks.AppBlocksText([new AurorisNet.AppBlocks.Blocks.ShippedTextSource(new([new(typeof(AttachmentStore).Assembly)]))])).BuildServiceProvider();
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = services };
        var file = Path.Combine(SiteDiagnostics.CreateTempSubdirectory("attachments-french-").FullName, "attachments.db");
        var store = Store($"Data Source={file};Pooling=False", text => new SqliteConnection(text),
            limits: new AttachmentSettings { Connection = "FilesDb", MaxAnonymousPendingFiles = 0, MaxStoredBytesPerOwner = 3 });
        var draft = Upload("draft.pdf", "application/pdf", "draft");
        var culture = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("fr-CA");
            await AurorisNet.AppBlocks.Blocks.VisitorText.ForRequest(Microsoft.AspNetCore.Http.EndpointFilterInvocationContext.Create(http), async _ => {
                Assert.Equal("Vous pouvez consulter ces fichiers, mais pas les modifier.", AttachmentEndpoints.NoChange(new(200)));
                Assert.Equal("Vous pouvez ajouter des fichiers ici, mais pas modifier ceux qui s’y trouvent déjà.", AttachmentEndpoints.NoChange(new(200, CanAdd: true)));
                Assert.StartsWith("Le stockage de fichiers n’est pas configuré", AttachmentEndpoints.Plain(new("", problem: AttachmentStoreProblem.NotSetUp)));
                Assert.StartsWith("Le stockage de fichiers n’est pas disponible", AttachmentEndpoints.Plain(new("")));
                var item = System.Text.Json.JsonSerializer.SerializeToElement(AttachmentEndpoints.Item(
                    new(1, "a.pdf", "application/pdf", 1, "", null, null, null, "member:1", default, "anonymous", default), new()));
                Assert.Equal(("une personne ayant ouvert une session", "anonyme"), (item.GetProperty("uploadedBy").GetString(), item.GetProperty("updatedBy").GetString()));
                var visitor = AttachmentOwner.Pending("sample.orders", Guid.NewGuid(), new());
                Assert.Equal("La limite de téléversements anonymes est atteinte.",
                    (await Assert.ThrowsAsync<AttachmentQuotaException>(() => store.AddAsync(visitor, draft, null, null, null, "anonymous", default))).Message);
                Assert.StartsWith("Les fichiers retirés de cet enregistrement occupent encore de l’espace",
                    (await Assert.ThrowsAsync<AttachmentQuotaException>(() => store.AddAsync(Order, draft, null, null, null, "member:1", default))).Message);
                return null;
            });
        }
        finally { System.Globalization.CultureInfo.CurrentUICulture = culture; }
    }

    [Fact]
    public async Task Pending_files_belong_to_their_uploader_move_to_the_record_and_expire_on_sqlite()
    {
        var file = Path.Combine(SiteDiagnostics.CreateTempSubdirectory("attachments-pending-").FullName, "attachments.db");
        var connectionString = new SqliteConnection($"Data Source={file};Pooling=False").ConnectionString;
        static System.Security.Claims.ClaimsPrincipal Member(string id) => new(new System.Security.Claims.ClaimsIdentity([new(System.Security.Claims.ClaimTypes.NameIdentifier, id)], "Test"));
        var submission = Guid.NewGuid();
        var mine = AttachmentOwner.Pending("sample.orders", submission, Member("7"));
        var theirs = AttachmentOwner.Pending("sample.orders", submission, Member("8"));
        var anonymous = AttachmentOwner.Pending("sample.orders", submission, new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity()));
        Assert.True(mine.IsPending);
        Assert.False(Order.IsPending);
        Assert.Equal("sample.orders", mine.ResourceAlias);
        Assert.Equal(submission + ":7", mine.Key);
        Assert.Equal(submission + ":", anonymous.Key);
        Assert.NotEqual(mine, theirs);

        var store = Store(connectionString, text => new SqliteConnection(text));
        var draft = await store.AddAsync(mine, Upload("draft.pdf", "application/pdf", "draft"), null, null, null, "member:7", default);
        Assert.Empty(await store.ListAsync(theirs, default));
        Assert.Null(await store.ReadAsync(theirs, draft.Id, default));
        Assert.True(await store.PendingForOthersAsync(theirs, submission, default));
        Assert.False(await store.PendingForOthersAsync(mine, submission, default));
        Assert.False(await store.PendingForOthersAsync(mine, Guid.NewGuid(), default));

        var limited = Store(connectionString, text => new SqliteConnection(text), limits: new AttachmentSettings { Connection = "FilesDb", MaxFilesPerOwner = 1 });
        var anotherSubmission = AttachmentOwner.Pending("another-resource", Guid.NewGuid(), Member("7"));
        await Assert.ThrowsAsync<AttachmentQuotaException>(() => limited.AddAsync(anotherSubmission, Upload("another.pdf", "application/pdf", "more"), null, null, null, "member:7", default));

        // Only the uploader's own pending files move, and they keep their ids.
        Assert.Equal(0, await store.AdoptAsync(theirs, Order, "member:8", default));
        Assert.Equal(1, await store.AdoptAsync(mine, Order, "member:7", default));
        Assert.Empty(await store.ListAsync(mine, default));
        Assert.Equal([draft.Id], (await store.ListAsync(Order, default)).Select(i => i.Id));

        // Files left pending past the lifetime go on the next pending operation; adopted files stay.
        var late = AttachmentOwner.Pending("sample.orders", Guid.NewGuid(), Member("7"));
        await store.AddAsync(late, Upload("late.pdf", "application/pdf", "late"), null, null, null, "member:7", default);
        Assert.Equal(0, await store.ExpirePendingAsync(default));
        Assert.Equal(1, await Store(connectionString, text => new SqliteConnection(text), pendingLifetimeHours: 0).ExpirePendingAsync(default));
        Assert.Empty(await store.ListAsync(late, default));
        Assert.Equal(1L, await Count(connectionString, text => new SqliteConnection(text), "SELECT COUNT(*) FROM APP_ATTACHMENT"));
        Assert.Equal([draft.Id], (await store.ListAsync(Order, default)).Select(i => i.Id));
    }

    [Fact]
    public async Task Adoption_can_commit_or_rollback_with_the_callers_transaction()
    {
        var root = SiteDiagnostics.CreateTempSubdirectory("attachment-transaction-").FullName;
        var file = Path.Combine(root, "files.db");
        var connectionString = $"Data Source={file};Pooling=False";
        try
        {
            var store = Store(connectionString, value => new SqliteConnection(value));
            var caller = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([new(System.Security.Claims.ClaimTypes.NameIdentifier, "7")], "Test"));
            var pending = AttachmentOwner.Pending(Order.Alias, Guid.NewGuid(), caller);
            var fileItem = await store.AddAsync(pending, Upload("pending.pdf", "application/pdf", "pending"), null, null, null, "7", TestContext.Current.CancellationToken);
            await using var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using (var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken))
            {
                Assert.Equal(1, await AttachmentStore.AdoptAsync(connection, transaction, pending, Order, "7", TestContext.Current.CancellationToken));
                await transaction.RollbackAsync(TestContext.Current.CancellationToken);
            }
            Assert.Equal(fileItem.Id, Assert.Single(await store.ListAsync(pending, TestContext.Current.CancellationToken)).Id);
            Assert.Empty(await store.ListAsync(Order, TestContext.Current.CancellationToken));
            await using (var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken))
            {
                Assert.Equal(1, await AttachmentStore.AdoptAsync(connection, transaction, pending, Order, "7", TestContext.Current.CancellationToken));
                await transaction.CommitAsync(TestContext.Current.CancellationToken);
            }
            Assert.Equal(fileItem.Id, Assert.Single(await store.ListAsync(Order, TestContext.Current.CancellationToken)).Id);
        }
        finally { File.Delete(file); Directory.Delete(root); }
    }

    [Fact]
    public async Task Owners_match_exactly_so_files_under_a_reused_alias_reach_no_one_until_migrated()
    {
        var file = Path.Combine(SiteDiagnostics.CreateTempSubdirectory("attachments-owner-").FullName, "attachments.db");
        var connectionString = new SqliteConnection($"Data Source={file};Pooling=False").ConnectionString;
        var store = Store(connectionString, text => new SqliteConnection(text));
        // Source A filed a file for its record 2 while its alias was orders.lines; A was then renamed, and source B took the alias.
        var first = new AttachmentOwner(AurorisNet.AppBlocks.Blocks.AppBlockValues.Udi(Guid.NewGuid()), "2");
        var second = new AttachmentOwner(AurorisNet.AppBlocks.Blocks.AppBlockValues.Udi(Guid.NewGuid()), "2");
        var old = await store.AddAsync(new("orders.lines", "2"), Upload("a.pdf", "application/pdf", "source A"), null, null, null, "member:1", default);
        foreach (var owner in new[] { first, second })
        {
            Assert.Empty(await store.ListAsync(owner, default));
            Assert.Null(await store.ReadAsync(owner, old.Id, default));
            Assert.Null(await store.RenameAsync(owner, old.Id, "taken.pdf", "member:2", default));
            Assert.False(await store.RemoveAsync(owner, old.Id, "member:2", default));
        }

        // The host moves the rows to the owner they belong to, which then reaches them, and B still does not.
        Assert.Equal(1, await store.MigrateOwnerAsync("orders.lines", first.Alias, default));
        Assert.Empty(await store.ListAsync(new("orders.lines", "2"), default));
        Assert.Equal(old.Id, Assert.Single(await store.ListAsync(first, default)).Id);
        Assert.Equal("source A", Encoding.UTF8.GetString((await store.ReadAsync(first, old.Id, default))!.Bytes));
        Assert.Equal("a-renamed.pdf", (await store.RenameAsync(first, old.Id, "a-renamed.pdf", "member:1", default))!.FileName);
        Assert.Empty(await store.ListAsync(second, default));
        Assert.Null(await store.ReadAsync(second, old.Id, default));
        Assert.True(await store.RemoveAsync(first, old.Id, "member:1", default));
        Assert.Empty(await store.ListAsync(first, default));
    }

    [Fact]
    public async Task A_rename_leaves_the_owner_columns_out_of_its_update_on_sqlite()
    {
        var file = Path.Combine(SiteDiagnostics.CreateTempSubdirectory("attachments-trigger-").FullName, "attachments.db");
        var connectionString = new SqliteConnection($"Data Source={file};Pooling=False").ConnectionString;
        var store = Store(connectionString, text => new SqliteConnection(text));
        var invoice = await store.AddAsync(Order, Upload("invoice.pdf", "application/pdf", "invoice"), null, null, null, "member:1", default);
        // As a host's owner-change triggers do, this one fires on any update that names OWNER_ALIAS, whether or not its value changes.
        await using (var connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var create = connection.CreateCommand();
            create.CommandText = "CREATE TRIGGER TEST_OWNER_CHANGE BEFORE UPDATE OF OWNER_ALIAS ON APP_ATTACHMENT_LINK BEGIN SELECT RAISE(ABORT, 'owner changed'); END";
            await create.ExecuteNonQueryAsync();
        }
        var renamed = await store.RenameAsync(Order, invoice.Id, "invoice-renamed.pdf", "member:3", default);
        Assert.Equal(("invoice-renamed.pdf", "member:3"), (renamed!.FileName, renamed.UpdatedBy));
        Assert.Equal("invoice-renamed.pdf", (await store.ReadAsync(Order, invoice.Id, default))!.FileName);
        // The trigger is live: a real owner change still meets it.
        Assert.Contains("owner changed", (await Assert.ThrowsAsync<AttachmentStoreException>(() => store.MigrateOwnerAsync(Order.Alias, "elsewhere", default))).Message);
    }

    private static AttachmentStore Store(string connectionString, Func<string, DbConnection> open, int pendingLifetimeHours = 24,
        AttachmentSettings? limits = null)
    {
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddTestConnections(connections => connections.AddConnection("FilesDb", _ => open(connectionString)));
        var provider = services.BuildServiceProvider();
        return new AttachmentStore(provider.GetRequiredService<AurorisNet.AppBlocks.Connections.IApplicationConnectionFactory>(),
            Options.Create(limits ?? new AttachmentSettings { Connection = "FilesDb", PendingLifetimeHours = pendingLifetimeHours }), NullLogger<AttachmentStore>.Instance);
    }

    private static AttachmentUpload Upload(string name, string type, string text) => new(name, type, Encoding.UTF8.GetBytes(text));

    private static string Sha(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static async Task<long> Count(string connectionString, Func<string, DbConnection> open, string sql)
    {
        await using var connection = open(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = AttachmentStore.Sql(DatabaseKinds.Of(connection), sql);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }
}
