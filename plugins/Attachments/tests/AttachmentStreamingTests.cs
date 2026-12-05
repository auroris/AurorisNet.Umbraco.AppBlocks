using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AurorisNet.AppBlocks.Attachments;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.Forms;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>
/// Uploads written from a stream and downloads read as one, the request path's throttled expiry, batched deletes, cancellation
/// while opening, and files that follow a record's creation and deletion. SQLite here, and SQL Server where LocalDB is installed.
/// </summary>
public sealed class AttachmentStreamingTests
{
    private static readonly AttachmentOwner Order = new("sample.orders", "4");

    [Fact]
    public async Task A_streamed_upload_is_counted_hashed_filed_and_read_back_as_a_stream_on_sqlite()
    {
        var (connectionString, root) = Sqlite("attachments-stream-");
        try { await ExerciseStreamsAsync(connectionString, text => new SqliteConnection(text)); }
        finally { SqliteConnection.ClearAllPools(); Directory.Delete(root, recursive: true); }
    }

    [LocalDbFact]
    public async Task A_streamed_upload_is_counted_hashed_filed_and_read_back_as_a_stream_on_sql_server()
    {
        const string master = @"Server=(localdb)\MSSQLLocalDB;Integrated Security=true;Connect Timeout=90;TrustServerCertificate=true";
        SiteDiagnostics.SweepLocalDb();
        var database = "att_stream_" + Guid.NewGuid().ToString("N")[..12];
        await using (var connection = new SqlConnection(master)) { await connection.OpenAsync(); await using var create = connection.CreateCommand(); create.CommandText = $"CREATE DATABASE [{database}]"; await create.ExecuteNonQueryAsync(); }
        try { await ExerciseStreamsAsync(master + $";Initial Catalog={database};Pooling=false", text => new SqlConnection(text)); }
        finally
        {
            SqlConnection.ClearAllPools();
            await using var connection = new SqlConnection(master); await connection.OpenAsync();
            await using var drop = connection.CreateCommand(); drop.CommandText = $"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]"; await drop.ExecuteNonQueryAsync();
        }
    }

    private static async Task ExerciseStreamsAsync(string connectionString, Func<string, DbConnection> open)
    {
        var store = Store(connectionString, open, "FilesDb-" + Guid.NewGuid().ToString("N"));
        // Larger than one copy buffer, so the bytes go in and come out in pieces.
        var bytes = new byte[300_000];
        new Random(7).NextBytes(bytes);

        // A seekable source is read in place from its current position; the bytes before it are not part of the upload.
        using var seekable = new MemoryStream(Encoding.ASCII.GetBytes("skip").Concat(bytes).ToArray());
        seekable.Position = 4;
        await using (var upload = await AttachmentUploadStream.CreateAsync("scan.pdf", "application/pdf", seekable, bytes.Length, default))
        {
            Assert.NotNull(upload);
            Assert.Equal(bytes.Length, upload.Length);
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), upload.Sha256);
            var item = await store.AddStreamAsync(Order, upload, "Invoice", null, null, "member:1", default);
            Assert.Equal((bytes.Length, upload.Sha256), (item.Size, item.Sha256));

            Assert.Equal(bytes, (await store.ReadAsync(Order, item.Id, default))!.Bytes);
            await using (var download = await store.OpenReadAsync(Order, item.Id, default))
            {
                Assert.NotNull(download);
                Assert.Equal(("scan.pdf", "application/pdf", (long)bytes.Length), (download.FileName, download.ContentType, download.Size));
                using var copy = new MemoryStream();
                await download.Content.CopyToAsync(copy);
                Assert.Equal(bytes, copy.ToArray());
            }
            // Another owner never opens the file.
            Assert.Null(await store.OpenReadAsync(new AttachmentOwner(Order.Alias, "5"), item.Id, default));
        }

        // A source that cannot seek is copied to a temporary file while it is hashed, and filed from there.
        await using (var upload = await AttachmentUploadStream.CreateAsync("note.txt", "text/plain", new ForwardOnly(Encoding.UTF8.GetBytes("forward only")), 100, default))
        {
            Assert.NotNull(upload);
            var item = await store.AddStreamAsync(Order, upload, null, null, null, "member:1", default);
            Assert.Equal("forward only", Encoding.UTF8.GetString((await store.ReadAsync(Order, item.Id, default))!.Bytes));
        }

        // One byte over the limit is refused while reading, before anything is written.
        Assert.Null(await AttachmentUploadStream.CreateAsync("big.bin", "application/octet-stream", new MemoryStream(new byte[101]), 100, default));
        Assert.Null(await AttachmentUploadStream.CreateAsync("big.bin", "application/octet-stream", new ForwardOnly(new byte[101]), 100, default));
        Assert.Equal(2, (await store.ListAsync(Order, default)).Count);
    }

    [Fact]
    public async Task A_streamed_upload_over_a_quota_is_refused_and_leaves_no_file_row()
    {
        var (connectionString, root) = Sqlite("attachments-quota-");
        try
        {
            var limits = new AttachmentSettings { Connection = "FilesDb-" + Guid.NewGuid().ToString("N"), MaxTotalBytesPerOwner = 10 };
            var store = Store(connectionString, text => new SqliteConnection(text), limits.Connection, limits);
            await using (var fits = await AttachmentUploadStream.CreateAsync("a.txt", "text/plain", new MemoryStream(new byte[8])))
                await store.AddStreamAsync(Order, fits!, null, null, null, "member:1", default);
            await using var over = await AttachmentUploadStream.CreateAsync("b.txt", "text/plain", new MemoryStream(new byte[8]));
            Assert.True((await Assert.ThrowsAsync<AttachmentQuotaException>(() => store.AddStreamAsync(Order, over!, null, null, null, "member:1", default))).SizeExceeded);
            Assert.Equal(1L, await CountAsync(connectionString, "SELECT COUNT(*) FROM APP_ATTACHMENT"));
        }
        finally { SqliteConnection.ClearAllPools(); Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task A_cancelled_open_disposes_its_connection_and_rethrows_the_cancellation()
    {
        var (connectionString, root) = Sqlite("attachments-cancel-");
        try
        {
            var disposed = 0;
            var store = Store(connectionString, text =>
            {
                var connection = new SqliteConnection(text);
                connection.Disposed += (_, _) => Interlocked.Increment(ref disposed);
                return connection;
            }, "FilesDb-" + Guid.NewGuid().ToString("N"));
            using var cancelled = new CancellationTokenSource();
            await cancelled.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.ListAsync(Order, cancelled.Token));
            Assert.Equal(1, disposed);
        }
        finally { SqliteConnection.ClearAllPools(); Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task The_request_path_expires_pending_files_at_most_once_a_minute_and_the_job_always()
    {
        var (connectionString, root) = Sqlite("attachments-expiry-");
        try
        {
            var name = "FilesDb-" + Guid.NewGuid().ToString("N");
            var store = Store(connectionString, text => new SqliteConnection(text), name, new AttachmentSettings { Connection = name, PendingLifetimeHours = 0 });
            var pending = new AttachmentOwner(AttachmentOwner.PendingPrefix + "sample.orders", Guid.NewGuid() + ":");
            await store.AddAsync(pending, Upload("first"), null, null, null, "anonymous", default);
            Assert.Equal(1, await store.ExpirePendingIfDueAsync(default));
            await store.AddAsync(pending, Upload("second"), null, null, null, "anonymous", default);
            Assert.Equal(0, await store.ExpirePendingIfDueAsync(default)); // Within the minute: nothing runs.
            Assert.Single(await store.ListAsync(pending, default));
            Assert.Equal(1, await store.ExpirePendingAsync(default)); // The hourly job's call is not throttled.
            Assert.Empty(await store.ListAsync(pending, default));
        }
        finally { SqliteConnection.ClearAllPools(); Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Purges_delete_in_batches_and_only_the_files_their_links_held()
    {
        var (connectionString, root) = Sqlite("attachments-batch-");
        try
        {
            // More files than one delete statement takes, so without the per-owner file quota.
            var name = "FilesDb-" + Guid.NewGuid().ToString("N");
            var store = Store(connectionString, text => new SqliteConnection(text), name, new AttachmentSettings { Connection = name, MaxFilesPerOwner = 0 });
            for (var i = 0; i < 250; i++) await store.AddAsync(Order, Upload("f" + i), null, null, null, "member:1", default);
            var other = new AttachmentOwner(Order.Alias, "5");
            var kept = await store.AddAsync(other, Upload("kept"), null, null, null, "member:1", default);
            var purge = await store.PurgeOwnerAsync(Order.Alias, Order.Key, default);
            Assert.Equal(250, purge.Links);
            Assert.Equal(250, purge.Files);
            Assert.Equal(Enumerable.Range(0, 250).Sum(i => ("f" + i).Length), purge.Bytes);
            Assert.Empty(await store.ListAsync(Order, default));
            Assert.Equal(kept.Id, Assert.Single(await store.ListAsync(other, default)).Id);
            Assert.Equal(1L, await CountAsync(connectionString, "SELECT COUNT(*) FROM APP_ATTACHMENT"));
        }
        finally { SqliteConnection.ClearAllPools(); Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task A_new_record_never_shows_files_left_under_its_key_by_a_deleted_record()
    {
        var (connectionString, root) = Sqlite("attachments-reuse-");
        try
        {
            var store = Store(connectionString, text => new SqliteConnection(text), "FilesDb-" + Guid.NewGuid().ToString("N"));
            var stale = await store.AddAsync(Order, Upload("deleted record's file"), null, null, null, "member:1", default);
            var pending = new AttachmentOwner(AttachmentOwner.PendingPrefix + Order.Alias, Guid.NewGuid() + ":7");
            var fresh = await store.AddAsync(pending, Upload("new record's file"), null, null, null, "member:7", default);
            await using var connection = await store.OpenConnectionAsync(default);
            Assert.Equal(1, await AttachmentStore.AdoptIntoNewRecordAsync(connection, null, pending, Order, "member:7", new AttachmentSettings(), default));
            Assert.Equal(fresh.Id, Assert.Single(await store.ListAsync(Order, default)).Id);
            Assert.Null(await store.ReadAsync(Order, stale.Id, default));
            Assert.Equal(1L, await CountAsync(connectionString, "SELECT COUNT(*) FROM APP_ATTACHMENT"));
        }
        finally { SqliteConnection.ClearAllPools(); Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Record_events_purge_a_deleted_record_and_clear_a_reused_key_on_create()
    {
        var (connectionString, root) = Sqlite("attachments-events-");
        try
        {
            var name = "FilesDb-" + Guid.NewGuid().ToString("N");
            var settings = new AttachmentSettings { Connection = name };
            var store = Store(connectionString, text => new SqliteConnection(text), name, settings);
            var resource = new Resource(Order.Alias);
            // The store has opened the database, so the events know the tables are there without asking the setup screen.
            await store.AddAsync(Order, Upload("one"), null, null, null, "member:1", default);
            await store.AddAsync(new AttachmentOwner(Order.Alias, "5"), Upload("other"), null, null, null, "member:1", default);
            IAttachmentRecordEvents events = new AttachmentRecordEvents(store, null!, Options.Create(settings), NullLogger<AttachmentRecordEvents>.Instance);

            await events.RecordDeletedAsync(resource, Order.Key, default);
            Assert.Empty(await store.ListAsync(Order, default));
            Assert.Single(await store.ListAsync(new AttachmentOwner(Order.Alias, "5"), default));

            await store.AddAsync(Order, Upload("left behind"), null, null, null, "member:1", default);
            await events.RecordCreatedAsync(resource, Order.Key, default);
            Assert.Empty(await store.ListAsync(Order, default));

            // A resource that adopts in its own create transaction keeps what it adopted.
            await store.AddAsync(Order, Upload("adopted"), null, null, null, "member:1", default);
            await events.RecordCreatedAsync(new SubmittedResource(Order.Alias), Order.Key, default);
            Assert.Single(await store.ListAsync(Order, default));
        }
        finally { SqliteConnection.ClearAllPools(); Directory.Delete(root, recursive: true); }
    }

    private static (string ConnectionString, string Root) Sqlite(string prefix)
    {
        var root = SiteDiagnostics.CreateTempSubdirectory(prefix).FullName;
        return ($"Data Source={Path.Combine(root, "files.db")};Pooling=False", root);
    }

    private static AttachmentStore Store(string connectionString, Func<string, DbConnection> open, string name, AttachmentSettings? limits = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddTestConnections(connections => connections.AddConnection(name, _ => open(connectionString)));
        var provider = services.BuildServiceProvider();
        return new AttachmentStore(provider.GetRequiredService<IApplicationConnectionFactory>(),
            Options.Create(limits ?? new AttachmentSettings { Connection = name }), NullLogger<AttachmentStore>.Instance);
    }

    private static AttachmentUpload Upload(string text) => new("file.txt", "text/plain", Encoding.UTF8.GetBytes(text));

    private static async Task<long> CountAsync(string connectionString, string sql)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    /// <summary>A request body as a network delivers it: read once, front to back.</summary>
    private sealed class ForwardOnly(byte[] bytes) : Stream
    {
        private readonly MemoryStream inner = new(bytes);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private class Resource(string alias) : IFormResource
    {
        public string Alias => alias;
        public string ContractVersion => "1";
        public IReadOnlyList<FormField> Fields => [];
        public Task<FormResult> InitializeAsync(FormExecutionContext context, CancellationToken ct) => throw new NotSupportedException();
        public Task<FormResult> LoadAsync(string key, FormExecutionContext context, CancellationToken ct) => throw new NotSupportedException();
        public Task<FormResult> CreateAsync(JsonElement input, FormExecutionContext context, CancellationToken ct) => throw new NotSupportedException();
        public Task<FormResult> UpdateAsync(string key, JsonElement input, string? checksum, FormExecutionContext context, CancellationToken ct) => throw new NotSupportedException();
        public Task<FormResult> DeleteAsync(string key, string? checksum, FormExecutionContext context, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class SubmittedResource(string alias) : Resource(alias), ISubmittedAttachmentOwner
    {
        public ValueTask<bool> ConfirmSubmissionAsync(string key, Guid submissionKey, FormExecutionContext context, CancellationToken ct) => ValueTask.FromResult(true);
    }
}
