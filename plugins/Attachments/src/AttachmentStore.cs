using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using AurorisNet.AppBlocks.Authentication;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Connections;
using Microsoft.Extensions.Options;
using AurorisNet.AppBlocks.Databases;

namespace AurorisNet.AppBlocks.Attachments;

/// <summary>
/// The record a file belongs to: the form resource's owner identifier and the record's key, as the form endpoints know them.
/// The store matches the identifier exactly, so files stored under any other alias belong to no one until
/// <see cref="AttachmentStore.MigrateOwnerAsync"/> moves them.
/// </summary>
public sealed record AttachmentOwner(string Alias, string Key)
{
    /// <summary>
    /// A SQL data source's document UDI, which a rename or move of the source leaves as it is, so another source given the old
    /// alias never reaches its files; a C# resource's registered alias.
    /// </summary>
    public static string ResourceId(Forms.IFormResource resource) => resource is DataSources.SqlDataSource sql
        ? Blocks.AppBlockValues.Udi(sql.Definition.Key) : resource.Alias;

    public static AttachmentOwner ForResource(Forms.IFormResource resource, string key) => new(ResourceId(resource), key);

    /// <summary>Prefix for files waiting for a new record to be saved.</summary>
    public const string PendingPrefix = "pending:";

    /// <summary>
    /// The owner of files uploaded for one submission of a form whose record is not saved yet: the resource's alias after
    /// <see cref="PendingPrefix"/>, and the submission key followed by the uploader's account key, so only the uploader
    /// reaches the files. An anonymous visitor has no account and is identified by the submission key alone.
    /// </summary>
    public static AttachmentOwner Pending(string resourceAlias, Guid submissionKey, ClaimsPrincipal uploader)
        => new(PendingPrefix + resourceAlias, PendingKey(submissionKey) + (uploader.Identities.Any(identity => identity.IsAuthenticated) ? ApplicationAccessPolicy.UserKey(uploader) : ""));

    /// <summary>What the key of every pending owner of one submission starts with, whoever uploaded.</summary>
    internal static string PendingKey(Guid submissionKey) => submissionKey.ToString("D") + ":";

    public bool IsPending => Alias.StartsWith(PendingPrefix, StringComparison.Ordinal);

    /// <summary>The form resource's alias, also for a pending owner.</summary>
    public string ResourceAlias => IsPending ? Alias[PendingPrefix.Length..] : Alias;
}

/// <summary>One of an owner's files. A file is stored once and never replaced: it can be renamed or removed, and a new version is a new file.</summary>
public sealed record AttachmentItem(long Id, string FileName, string ContentType, long Size, string Sha256, string? Purpose, string? Label, string? Notes,
    string UploadedBy, DateTime UploadedAt, string UpdatedBy, DateTime UpdatedAt);

public sealed record AttachmentContent(long Id, string FileName, string ContentType, long Size, string Sha256, byte[] Bytes);

public sealed record AttachmentUpload(string FileName, string ContentType, byte[] Bytes);

/// <summary>What a purge deleted: removed links, their files, and those files' bytes.</summary>
public sealed record AttachmentPurge(int Links, int Files, long Bytes);

/// <summary>
/// The two attachment tables, in whichever registered connection <see cref="AttachmentSettings.Connection"/> names.
/// Every method takes the owner and checks it in SQL: a file id that is not the file of one of that owner's live links is
/// simply not found, so a readable record can never be paired with another record's file. The store runs on SQLite, SQL Server, PostgreSQL and Oracle 12c or later, so the files can sit beside
/// the application's data; the PostgreSQL and Oracle scripts and SQL have live tests of their own, which run only on request against
/// a database the developer supplies (see docs/developing.md), so no CI run covers them. Every way the database can refuse the store surfaces as an
/// <see cref="AttachmentStoreException"/>, and a problem that needs an administrator is logged once, with what to do, until it goes away.
/// </summary>
public sealed partial class AttachmentStore(IApplicationConnectionFactory connections, IOptions<AttachmentSettings> settings, ILogger<AttachmentStore> logger)
{
    public static readonly ApplicationSchema Schema = ApplicationSchema.FromReleaseAssembly(typeof(AttachmentStore).Assembly, "AppBlocks.Attachments/Tables", "AppBlocks:Attachments/Schema");

    /// <summary>The tables the store reads and writes, which an administrator can also create from the schema's script.</summary>
    public static readonly IReadOnlyList<string> Tables = ["APP_ATTACHMENT", "APP_ATTACHMENT_LINK"];

    /// <summary>Which problem has been logged per connection name, because a request's store does not outlive the request.</summary>
    private static readonly ConcurrentDictionary<string, AttachmentStoreProblem> Reported = new(StringComparer.OrdinalIgnoreCase);

    public Task<IReadOnlyList<AttachmentItem>> ListAsync(AttachmentOwner owner, CancellationToken ct) => GuardAsync(write: false, async () =>
    {
        await using var connection = await OpenAsync(ct);
        return await ListAsync(connection, null, owner, null, ct);
    });

    /// <summary>The file of one of the owner's live links, with its bytes; null when it is not one.</summary>
    public Task<AttachmentContent?> ReadAsync(AttachmentOwner owner, long id, CancellationToken ct) => GuardAsync<AttachmentContent?>(write: false, async () =>
    {
        await using var connection = await OpenAsync(ct);
        await using var command = Command(connection, null, """
            SELECT a.ATTACHMENT_ID, a.FILE_NAME, a.CONTENT_TYPE, a.SIZE, a.SHA256, a.CONTENT
            FROM APP_ATTACHMENT_LINK l JOIN APP_ATTACHMENT a ON a.ATTACHMENT_ID = l.ATTACHMENT_ID
            WHERE l.OWNER_ALIAS = @alias AND l.OWNER_KEY = @key AND l.REMOVED_AT IS NULL AND l.ATTACHMENT_ID = @id
            """, ("@alias", owner.Alias), ("@key", owner.Key), ("@id", id));
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return new AttachmentContent(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetInt64(3), reader.GetString(4), (byte[])reader.GetValue(5));
    });

    public Task<AttachmentItem> AddAsync(AttachmentOwner owner, AttachmentUpload file, string? purpose, string? label, string? notes, string by, CancellationToken ct) => GuardAsync(write: true, async () =>
    {
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(file.Bytes));
        return await AddAsync(owner, file.Bytes.LongLength, purpose, label, notes, by, ct,
            (connection, transaction, now) => InsertFileAsync(connection, transaction, file.FileName, file.ContentType, file.Bytes.LongLength, sha256, file.Bytes, by, now, ct));
    });

    /// <summary>
    /// Files an upload that <see cref="AttachmentUploadStream.CreateAsync"/> has counted and hashed, writing its bytes from its stream.
    /// The provider streams the content into the database.
    /// The caller keeps the upload and disposes it.
    /// </summary>
    public Task<AttachmentItem> AddStreamAsync(AttachmentOwner owner, AttachmentUploadStream file, string? purpose, string? label, string? notes, string by, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(file);
        return GuardAsync(write: true, () => AddAsync(owner, file.Length, purpose, label, notes, by, ct,
            (connection, transaction, now) => InsertFileAsync(connection, transaction, file, by, now, ct)));
    }

    /// <summary>
    /// Writes the file row first and only then takes the quota lock for the check and the link, so the link table is not held
    /// while a large file is written. A file row has no owner until its link is inserted, so the totals the check reads are the
    /// same either way, and a refusal rolls the file row back with the rest. An unlocked check first refuses an upload that is
    /// already over a quota before its bytes are written.
    /// </summary>
    private async Task<AttachmentItem> AddAsync(AttachmentOwner owner, long size, string? purpose, string? label, string? notes, string by, CancellationToken ct,
        Func<DbConnection, DbTransaction, DateTime, Task<long>> insertFile)
    {
        var limits = settings.Value;
        await using var connection = await OpenAsync(ct);
        await CheckQuotaAsync(connection, null, owner, limits, size, null, ct);
        await using var transaction = await BeginWriteAsync(connection, ct);
        var now = DateTime.UtcNow;
        var id = await insertFile(connection, transaction, now);
        await CheckQuotaAsync(connection, transaction, owner, limits, size, null, ct);
        await using var link = Command(connection, transaction, """
            INSERT INTO APP_ATTACHMENT_LINK (OWNER_ALIAS, OWNER_KEY, ATTACHMENT_ID, PURPOSE, LABEL, NOTES, CREATED_BY, CREATED_AT, UPDATED_BY, UPDATED_AT)
            VALUES (@alias, @key, @id, @purpose, @label, @notes, @by, @now, @by, @now)
            """, ("@alias", owner.Alias), ("@key", owner.Key), ("@id", id), ("@purpose", Trim(purpose)), ("@label", Trim(label)), ("@notes", Trim(notes)), ("@by", by), ("@now", now));
        await link.ExecuteNonQueryAsync(ct);
        var item = (await ListAsync(connection, transaction, owner, id, ct)).Single();
        await transaction.CommitAsync(ct);
        return item;
    }

    /// <summary>
    /// The file of one of the owner's live links, opened for reading; null when it is not one. The download streams the
    /// bytes with <see cref="CommandBehavior.SequentialAccess"/>, keeping the connection open until the download
    /// is disposed. Dispose the result, for a
    /// response with <c>HttpResponse.RegisterForDisposeAsync</c>.
    /// </summary>
    public Task<AttachmentDownload?> OpenReadAsync(AttachmentOwner owner, long id, CancellationToken ct) => GuardAsync<AttachmentDownload?>(write: false, async () =>
    {
        var connection = await OpenAsync(ct);
        DbCommand? command = null;
        DbDataReader? reader = null;
        try
        {
            command = Command(connection, null, """
                SELECT a.ATTACHMENT_ID, a.FILE_NAME, a.CONTENT_TYPE, a.SIZE, a.SHA256, a.CONTENT
                FROM APP_ATTACHMENT_LINK l JOIN APP_ATTACHMENT a ON a.ATTACHMENT_ID = l.ATTACHMENT_ID
                WHERE l.OWNER_ALIAS = @alias AND l.OWNER_KEY = @key AND l.REMOVED_AT IS NULL AND l.ATTACHMENT_ID = @id
                """, ("@alias", owner.Alias), ("@key", owner.Key), ("@id", id));
            reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess | CommandBehavior.SingleRow, ct);
            if (!await reader.ReadAsync(ct))
            {
                await DisposeAllAsync(reader, command, connection);
                return null;
            }
            // Sequential access reads the columns in order, the content last.
            var (fileId, name, type, size, sha256) = (reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetInt64(3), reader.GetString(4));
            // Oracle inherits DbDataReader.GetStream, which buffers GetBytes. Its native BLOB locator is a stream.
            var content = DatabaseKinds.Of(connection) is DatabaseDialect.Oracle or DatabaseDialect.Oracle11g
                ? (Stream)reader.GetType().GetMethod("GetOracleBlob", [typeof(int)])!.Invoke(reader, [5])!
                : reader.GetStream(5);
            return new AttachmentDownload(fileId, name, type, size, sha256, content, reader, command, connection);
        }
        catch
        {
            await DisposeAllAsync(reader, command, connection);
            throw;
        }
    });

    private static async Task DisposeAllAsync(params IAsyncDisposable?[] items)
    {
        foreach (var item in items) if (item is not null) await item.DisposeAsync();
    }

    /// <summary>
    /// Renames one of an owner's files without changing its bytes or id. Null when the id is not the file of one of the owner's live links.
    /// The link's owner columns are left out of the update, so a host's triggers on an owner change (SQL Server's <c>UPDATE(OWNER_ALIAS)</c>,
    /// SQLite's <c>UPDATE OF OWNER_ALIAS</c>) do not take a rename for one.
    /// </summary>
    public Task<AttachmentItem?> RenameAsync(AttachmentOwner owner, long id, string fileName, string by, CancellationToken ct) => GuardAsync<AttachmentItem?>(write: true, async () =>
    {
        await using var connection = await OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using var link = Command(connection, transaction, """
            UPDATE APP_ATTACHMENT_LINK SET UPDATED_BY = @by, UPDATED_AT = @now
            WHERE OWNER_ALIAS = @alias AND OWNER_KEY = @key AND ATTACHMENT_ID = @id AND REMOVED_AT IS NULL
            """, ("@by", by), ("@now", DateTime.UtcNow), ("@alias", owner.Alias), ("@key", owner.Key), ("@id", id));
        if (await link.ExecuteNonQueryAsync(ct) != 1) return null;
        await using var rename = Command(connection, transaction,
            "UPDATE APP_ATTACHMENT SET FILE_NAME = @name WHERE ATTACHMENT_ID = @id", ("@name", fileName), ("@id", id));
        await rename.ExecuteNonQueryAsync(ct);
        var item = (await ListAsync(connection, transaction, owner, id, ct)).Single();
        await transaction.CommitAsync(ct);
        return item;
    });

    /// <summary>Removes the link whose file is <paramref name="id"/>: it leaves the lists, and its rows stay for the purge. False when it is not one of the owner's files.</summary>
    public Task<bool> RemoveAsync(AttachmentOwner owner, long id, string by, CancellationToken ct) => GuardAsync(write: true, async () =>
    {
        await using var connection = await OpenAsync(ct);
        await using var command = Command(connection, null, """
            UPDATE APP_ATTACHMENT_LINK SET REMOVED_BY = @by, REMOVED_AT = @now
            WHERE OWNER_ALIAS = @alias AND OWNER_KEY = @key AND ATTACHMENT_ID = @id AND REMOVED_AT IS NULL
            """, ("@by", by), ("@now", DateTime.UtcNow), ("@alias", owner.Alias), ("@key", owner.Key), ("@id", id));
        return await command.ExecuteNonQueryAsync(ct) == 1;
    });

    /// <summary>
    /// Moves every link stored under <paramref name="fromAlias"/>, such as a SQL data source's alias from before owners were its
    /// document UDI, to <paramref name="toAlias"/>, and returns how many moved. This is how a host keeps files stored under an
    /// earlier alias: the store matches owners exactly, so nothing lists, reads, renames or removes them until they are moved.
    /// </summary>
    public Task<int> MigrateOwnerAsync(string fromAlias, string toAlias, CancellationToken ct = default) => GuardAsync(write: true, async () =>
    {
        if (string.IsNullOrWhiteSpace(fromAlias) || string.IsNullOrWhiteSpace(toAlias) || string.Equals(fromAlias, toAlias, StringComparison.Ordinal)) return 0;
        await using var connection = await OpenAsync(ct);
        await using var command = Command(connection, null, """
            UPDATE APP_ATTACHMENT_LINK SET OWNER_ALIAS = @to
            WHERE OWNER_ALIAS = @from
            """, ("@to", toAlias), ("@from", fromAlias));
        return await command.ExecuteNonQueryAsync(ct);
    });

    /// <summary>Deletes the links removed before <paramref name="removedBefore"/> with their files.</summary>
    public Task<AttachmentPurge> PurgeAsync(DateTime removedBefore, CancellationToken ct) => GuardAsync(write: true, async () =>
    {
        await using var connection = await OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var purge = await DeleteLinksAsync(connection, transaction, "REMOVED_AT IS NOT NULL AND REMOVED_AT < @before", ct, ("@before", removedBefore));
        await transaction.CommitAsync(ct);
        if (purge.Links > 0) logger.LogInformation("Purged {Links} removed attachment link(s) and {Files} file(s), {Bytes} bytes.", purge.Links, purge.Files, purge.Bytes);
        return purge;
    });

    /// <summary>
    /// Deletes every attachment link belonging to (<paramref name="resource"/>, <paramref name="recordKey"/>) and any attachment rows
    /// that are no longer referenced by any link, opening the store's own connection and transaction.
    /// </summary>
    public Task<AttachmentPurge> PurgeOwnerAsync(string resource, string recordKey, CancellationToken ct = default) => GuardAsync(write: true, async () =>
    {
        await using var connection = await OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var purge = await PurgeOwnerAsync(connection, transaction, resource, recordKey, ct);
        await transaction.CommitAsync(ct);
        return purge;
    });

    /// <summary>
    /// Deletes every attachment link belonging to (<paramref name="resource"/>, <paramref name="recordKey"/>) and any attachment rows
    /// that are no longer referenced by any link, using the caller's open connection and transaction.
    /// Neither connection nor transaction is disposed or committed here, so record deletion and attachment cleanup commit together.
    /// </summary>
    public static Task<AttachmentPurge> PurgeOwnerAsync(DbConnection connection, DbTransaction? transaction,
        string resource, string recordKey, CancellationToken ct = default)
        => PurgeOwnerAsync(connection, transaction, [(resource, recordKey)], ct);

    /// <summary>
    /// Deletes every attachment link belonging to any of <paramref name="resources"/> for <paramref name="recordKey"/> and any
    /// now-unreferenced attachment rows, using the caller's open connection and transaction.
    /// </summary>
    public static Task<AttachmentPurge> PurgeOwnerAsync(DbConnection connection, DbTransaction? transaction,
        IEnumerable<string> resources, string recordKey, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(resources);
        return PurgeOwnerAsync(connection, transaction, resources.Select(resource => (resource, recordKey)), ct);
    }

    /// <summary>
    /// Deletes every attachment link belonging to any of <paramref name="owners"/> and those links' files that no other link
    /// references, using the caller's open connection and transaction.
    /// </summary>
    public static async Task<AttachmentPurge> PurgeOwnerAsync(DbConnection connection, DbTransaction? transaction,
        IEnumerable<(string Resource, string RecordKey)> owners, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(owners);
        var total = new AttachmentPurge(0, 0, 0);
        foreach (var (resource, recordKey) in owners)
        {
            if (string.IsNullOrWhiteSpace(resource) || string.IsNullOrWhiteSpace(recordKey)) continue;
            // Only the files these links held go, in batches, rather than every unreferenced file in the table.
            var purge = await DeleteLinksAsync(connection, transaction, "OWNER_ALIAS = @alias AND OWNER_KEY = @key", ct, ("@alias", resource), ("@key", recordKey));
            total = new AttachmentPurge(total.Links + purge.Links, total.Files + purge.Files, total.Bytes + purge.Bytes);
        }
        return total;
    }

    /// <summary>Purges all spellings of a positive integer owner key, including legacy zero-padded keys,
    /// on SQLite and SQL Server. The caller supplies the resource aliases and owns the transaction.</summary>
    public static async Task<AttachmentPurge> PurgeNumericOwnerAsync(DbConnection connection, DbTransaction transaction,
        IEnumerable<string> resources, int recordKey, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(recordKey);
        var aliases = resources.Distinct().Select((alias, i) => (Name: "@alias" + i, Value: (object?)alias)).ToArray();
        if (aliases.Length == 0) return new(0, 0, 0);
        // SQL Server also accepts padding, a leading sign or whitespace. Compile for the actual key
        // so the index can seek the prefix in @suffix before converting those candidates.
        var key = recordKey.ToString(CultureInfo.InvariantCulture);
        var filter = DatabaseKinds.Of(connection) switch
        {
            DatabaseDialect.SqlServer => "(OWNER_KEY=@key OR ((OWNER_KEY < '1' OR OWNER_KEY LIKE @suffix) AND TRY_CONVERT(int, OWNER_KEY)=@id)) OPTION (RECOMPILE)",
            DatabaseDialect.Sqlite => "OWNER_KEY NOT GLOB '*[^0-9]*' AND CAST(OWNER_KEY AS INTEGER)=@id",
            _ => throw new NotSupportedException("Numeric owner cleanup requires SQLite or SQL Server.")
        };
        var owners = new List<(string Resource, string RecordKey)>();
        await using (var command = Command(connection, transaction,
            $"SELECT DISTINCT OWNER_ALIAS, OWNER_KEY FROM APP_ATTACHMENT_LINK WHERE OWNER_ALIAS IN ({string.Join(", ", aliases.Select(a => a.Name))}) AND {filter}",
            [.. aliases, ("@id", recordKey), ("@key", key), ("@suffix", key + "[^0-9]%")]))
        await using (var reader = await command.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct)) owners.Add((reader.GetString(0), reader.GetString(1)));
        return await PurgeOwnerAsync(connection, transaction, owners, ct);
    }

    /// <summary>
    /// Adopts pending files into a record the caller has just created in its own transaction, after deleting every link and file
    /// already stored under the record's key. A new record cannot own earlier files: links left by a deleted record whose key the
    /// database hands out again would otherwise show that record's files on the new one. Use it only for a record created in
    /// <paramref name="transaction"/>, never for an existing record, whose files it would delete. Otherwise as
    /// <see cref="AdoptAsync(DbConnection, DbTransaction?, AttachmentOwner, AttachmentOwner, string, AttachmentSettings, CancellationToken)"/>.
    /// </summary>
    public static async Task<int> AdoptIntoNewRecordAsync(DbConnection connection, DbTransaction? transaction,
        AttachmentOwner pending, AttachmentOwner owner, string by, AttachmentSettings limits, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (!pending.IsPending || owner.IsPending || pending.ResourceAlias != owner.Alias)
            throw new ArgumentException("Adopt pending files into a saved record of the same resource.");
        await using var ownedTransaction = transaction is null ? await BeginWriteAsync(connection, ct) : null;
        transaction ??= ownedTransaction!;
        await PurgeOwnerAsync(connection, transaction, owner.Alias, owner.Key, ct);
        var moved = await AdoptAsync(connection, transaction, pending, owner, by, limits, ct);
        if (ownedTransaction is not null) await ownedTransaction.CommitAsync(ct);
        return moved;
    }

    /// <summary>
    /// Gives the pending owner's live files to <paramref name="owner"/>, the record its form has saved, and returns how many moved.
    /// The files keep their ids, so a list the runtime holds stays valid.
    /// </summary>
    public Task<int> AdoptAsync(AttachmentOwner pending, AttachmentOwner owner, string by, CancellationToken ct) => GuardAsync(write: true, async () =>
    {
        await using var connection = await OpenAsync(ct);
        return await AdoptAsync(connection, null, pending, owner, by, settings.Value, ct);
    });

    /// <summary>
    /// Opens the attachments database, its tables ensured as every store operation ensures them, for a resource that adopts
    /// pending files in its own create transaction with <see cref="AdoptAsync(DbConnection, DbTransaction?, AttachmentOwner, AttachmentOwner, string, AttachmentSettings, CancellationToken)"/>.
    /// The record's tables must be in this database, so the record and the adoption commit together. The caller begins and
    /// commits the transaction and disposes the connection. A database that cannot be used throws an <see cref="AttachmentStoreException"/>.
    /// </summary>
    public Task<DbConnection> OpenConnectionAsync(CancellationToken ct) => GuardAsync(write: false, () => OpenAsync(ct));

    /// <summary>
    /// Adopts files on the caller's open attachment database connection and transaction, opened with
    /// <see cref="OpenConnectionAsync"/> so the attachment tables are there before the transaction begins. The caller authorizes
    /// both owners. This overload uses the default quotas. Pass the site's attachment settings to apply configured quotas.
    /// A supplied transaction is left open so record creation and adoption can commit together.
    /// </summary>
    public static Task<int> AdoptAsync(DbConnection connection, DbTransaction? transaction,
        AttachmentOwner pending, AttachmentOwner owner, string by, CancellationToken ct)
        => AdoptAsync(connection, transaction, pending, owner, by, new AttachmentSettings(), ct);

    /// <summary>Adopts pending files under the site's configured quotas. If the caller supplies a transaction, its
    /// PostgreSQL or Oracle isolation level must be read committed when quotas are enabled so the check can see earlier commits.
    /// A quota refusal leaves the pending files in place. Without a supplied transaction this method commits the adoption.</summary>
    public static async Task<int> AdoptAsync(DbConnection connection, DbTransaction? transaction,
        AttachmentOwner pending, AttachmentOwner owner, string by, AttachmentSettings limits, CancellationToken ct)
    {
        if (!pending.IsPending || owner.IsPending || pending.ResourceAlias != owner.Alias)
            throw new ArgumentException("Adopt pending files into a saved record of the same resource.");
        await using var ownedTransaction = transaction is null ? await BeginWriteAsync(connection, ct) : null;
        transaction ??= ownedTransaction!;
        await CheckQuotaAsync(connection, transaction, owner, limits, 0, pending, ct);
        await using var command = Command(connection, transaction, """
            UPDATE APP_ATTACHMENT_LINK SET OWNER_ALIAS = @alias, OWNER_KEY = @key, UPDATED_BY = @by, UPDATED_AT = @now
            WHERE OWNER_ALIAS = @pendingAlias AND OWNER_KEY = @pendingKey AND REMOVED_AT IS NULL
            """, ("@alias", owner.Alias), ("@key", owner.Key), ("@by", by), ("@now", DateTime.UtcNow), ("@pendingAlias", pending.Alias), ("@pendingKey", pending.Key));
        var moved = await command.ExecuteNonQueryAsync(ct);
        if (ownedTransaction is not null) await ownedTransaction.CommitAsync(ct);
        return moved;
    }

    private static ValueTask<DbTransaction> BeginWriteAsync(DbConnection connection, CancellationToken ct)
        => DatabaseKinds.Of(connection) is DatabaseDialect.Postgres or DatabaseDialect.Oracle or DatabaseDialect.Oracle11g
            ? connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct)
            : connection.BeginTransactionAsync(ct);

    /// <summary>Serialize uploads and adoption before acquiring a submission row lock.</summary>
    public static Task LockPendingAsync(DbConnection connection, DbTransaction transaction, AttachmentOwner pending, CancellationToken ct)
    {
        if (!pending.IsPending) throw new ArgumentException("Expected a pending owner.", nameof(pending));
        return LockOwnersAsync(connection, transaction, pending, null, false, ct);
    }

    private static async Task LockOwnersAsync(DbConnection connection, DbTransaction transaction, AttachmentOwner owner,
        AttachmentOwner? pending, bool quotas, CancellationToken ct)
    {
        var kind = DatabaseKinds.Of(connection);
        if (kind == DatabaseDialect.SqlServer)
        {
            // A pending upload and its adoption share the uploader lock; each adoption also locks the target.
            // Use the same lock order on every connection, including when both owners are initially empty.
            var owners = pending is null ? new[] { owner } : [pending, owner];
            foreach (var resource in owners.Select(LockResource).Distinct())
            {
                await using var command = Command(connection, transaction, """
                    DECLARE @result int;
                    EXEC @result = sys.sp_getapplock @Resource = @resourceName, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 30000;
                    IF @result < 0 THROW 50001, 'Could not acquire the attachment quota lock.', 1;
                    """, ("@resourceName", resource));
                await command.ExecuteNonQueryAsync(ct);
            }
        }
        else
        {
            // No existing row can lock the first attachment of an owner. Serialize link changes before reading either
            // owner's totals, including uploads to the pending submission while its links are being adopted.
            var lockSql = kind switch
            {
                DatabaseDialect.Sqlite => "UPDATE APP_ATTACHMENT_LINK SET UPDATED_AT = UPDATED_AT WHERE 1 = 0",
                _ when quotas && transaction.IsolationLevel is IsolationLevel.Serializable or IsolationLevel.RepeatableRead or IsolationLevel.Snapshot
                    => throw new InvalidOperationException("Checking attachment quotas requires a read committed PostgreSQL or Oracle transaction."),
                _ => "LOCK TABLE APP_ATTACHMENT_LINK IN SHARE ROW EXCLUSIVE MODE",
            };
            await using (var command = Command(connection, transaction, lockSql))
                await command.ExecuteNonQueryAsync(ct);
        }
    }

    private static string? Uploader(AttachmentOwner target) => target.IsPending && target.Key.Length > 37 && target.Key[36] == ':'
        && Guid.TryParseExact(target.Key[..36], "D", out _) ? target.Key[37..] : null;

    private static string LockResource(AttachmentOwner target)
    {
        var identity = target.IsPending && target.Key.Length == 37 && target.Key.EndsWith(':') ? "anonymous-pending"
            : Uploader(target) is { } user ? "pending-uploader:" + user : "record:" + target.Alias + "\0" + target.Key;
        return "AppBlocks:Attachments:" + Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(identity.ToUpperInvariant())));
    }

    /// <summary>
    /// Refuses a change that would take <paramref name="owner"/> past a quota. The transaction serializes changes
    /// to the quota until the link is written. A call without a transaction is an early, unlocked check.
    /// </summary>
    private static async Task CheckQuotaAsync(DbConnection connection, DbTransaction? transaction, AttachmentOwner owner,
        AttachmentSettings limits, long uploadBytes, AttachmentOwner? pending, CancellationToken ct)
    {
        var anonymous = owner.IsPending && owner.Key.Length == 37 && owner.Key.EndsWith(':');
        var quotas = anonymous || limits.MaxFilesPerOwner > 0 || limits.MaxTotalBytesPerOwner > 0 || limits.StoredBytesLimit > 0;
        if (!quotas && !owner.IsPending && pending is null) return;
        if (transaction is not null) await LockOwnersAsync(connection, transaction, owner, pending, quotas, ct);
        var kind = DatabaseKinds.Of(connection);
        if (!quotas) return;
        if (anonymous)
        {
            var totals = await TotalsAsync(owner, anonymousPool: true);
            if (totals.Count >= limits.MaxAnonymousPendingFiles || uploadBytes > limits.MaxAnonymousPendingBytes - totals.Bytes)
                throw new AttachmentQuotaException(VisitorText.Text["fileAnonymousLimit", "The anonymous upload limit has been reached."], true);
        }
        var (additionalCount, additionalBytes, _) = pending is null ? (1L, uploadBytes, 0L) : await TotalsAsync(pending);
        if (additionalCount == 0) return;
        var (count, bytes, stored) = await TotalsAsync(owner, Uploader(owner));
        if (limits.MaxFilesPerOwner > 0 && additionalCount > limits.MaxFilesPerOwner - count)
            throw new AttachmentQuotaException(pending is null
                ? VisitorText.Format("fileCountReached", "This record already has the maximum of {0} files.", limits.MaxFilesPerOwner)
                : VisitorText.Format("fileCountExceeded", "Adding these files would take this record past the maximum of {0} files.", limits.MaxFilesPerOwner), false);
        if (limits.MaxTotalBytesPerOwner > 0 && additionalBytes > limits.MaxTotalBytesPerOwner - bytes)
            throw new AttachmentQuotaException(pending is null
                ? VisitorText.Text["fileUploadTotal", "Uploading this file would exceed the total file size allowed for this record."]
                : VisitorText.Text["fileTotalExceeded", "Adding these files would exceed the total file size allowed for this record."], true);
        // A removed file keeps its bytes until the purge, so uploading and removing in turn is stopped here.
        if (limits.StoredBytesLimit > 0 && additionalBytes > limits.StoredBytesLimit - stored)
            throw new AttachmentQuotaException(VisitorText.Text["fileStoredTotal", "This record's removed files still take up space, and there is no room for more. Ask an administrator to purge removed files."], true);

        async Task<(long Count, long Bytes, long Stored)> TotalsAsync(AttachmentOwner target, string? uploader = null, bool anonymousPool = false)
        {
            // Locking reads also see current links when a caller uses SQL Server snapshot isolation.
            var hint = kind == DatabaseDialect.SqlServer ? " WITH (READCOMMITTEDLOCK)" : "";
            var ownerFilter = "l.OWNER_ALIAS = @alias AND l.OWNER_KEY = @key";
            (string, object?)[] parameters = [("@alias", target.Alias), ("@key", target.Key)];
            if (anonymousPool)
            {
                var length = kind == DatabaseDialect.SqlServer ? "LEN" : "LENGTH";
                ownerFilter = $"l.OWNER_ALIAS LIKE 'pending:%' AND {length}(l.OWNER_KEY) = 37 AND l.OWNER_KEY LIKE '%:'";
                parameters = [];
            }
            else if (uploader is not null)
            {
                var suffix = kind == DatabaseDialect.SqlServer ? "SUBSTRING(l.OWNER_KEY, 38, 4000)" : "SUBSTR(l.OWNER_KEY, 38)";
                ownerFilter = $"l.OWNER_ALIAS LIKE 'pending:%' AND {suffix} = @uploader";
                parameters = [("@uploader", uploader)];
            }
            // The anonymous pool counts removed files as active: an expiry clears them within the day.
            var active = anonymousPool ? "1 = 1" : "l.REMOVED_AT IS NULL";
            await using var command = Command(connection, transaction, $"""
                SELECT COUNT(CASE WHEN {active} THEN 1 END), COALESCE(SUM(CASE WHEN {active} THEN a.SIZE ELSE 0 END), 0), COALESCE(SUM(a.SIZE), 0)
                FROM APP_ATTACHMENT_LINK l{hint} JOIN APP_ATTACHMENT a{hint} ON a.ATTACHMENT_ID = l.ATTACHMENT_ID
                WHERE {ownerFilter}
                """, parameters);
            await using var reader = await command.ExecuteReaderAsync(ct);
            await reader.ReadAsync(ct);
            return (Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture), Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture));
        }
    }

    /// <summary>Whether another uploader than <paramref name="pending"/>'s has live files pending under the same submission key.</summary>
    public Task<bool> PendingForOthersAsync(AttachmentOwner pending, Guid submissionKey, CancellationToken ct) => GuardAsync(write: false, async () =>
    {
        await using var connection = await OpenAsync(ct);
        // The submission key is a GUID and the colon after it is no LIKE wildcard, so the prefix matches literally in every database.
        await using var command = Command(connection, null, """
            SELECT COUNT(*) FROM APP_ATTACHMENT_LINK
            WHERE OWNER_ALIAS = @alias AND OWNER_KEY LIKE @submission AND OWNER_KEY <> @key AND REMOVED_AT IS NULL
            """, ("@alias", pending.Alias), ("@submission", AttachmentOwner.PendingKey(submissionKey) + "%"), ("@key", pending.Key));
        return Convert.ToInt64(await command.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture) > 0;
    });

    /// <summary>
    /// Deletes the pending files uploaded more than <see cref="AttachmentSettings.PendingLifetimeHours"/> ago, whose form was never
    /// saved, with their rows. The hourly cleanup job calls this; the pending endpoints call <see cref="ExpirePendingIfDueAsync"/>.
    /// </summary>
    public Task<int> ExpirePendingAsync(CancellationToken ct) => GuardAsync(write: true, async () =>
    {
        await using var connection = await OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        // A file adopted after it was selected no longer matches when its link is deleted, so it keeps its record.
        var expired = await DeleteLinksAsync(connection, transaction, "OWNER_ALIAS LIKE @pending AND CREATED_AT < @before", ct,
            ("@pending", AttachmentOwner.PendingPrefix + "%"),
            ("@before", DateTime.UtcNow.AddHours(-Math.Max(0, settings.Value.PendingLifetimeHours))));
        await transaction.CommitAsync(ct);
        return expired.Links;
    });

    /// <summary>When each connection's pending files were last expired from a request, as <see cref="Environment.TickCount64"/>.</summary>
    private static readonly ConcurrentDictionary<string, long> LastRequestExpiry = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How often a request may expire pending files, per connection and process. The hourly job runs regardless.</summary>
    private static readonly TimeSpan RequestExpiryInterval = TimeSpan.FromMinutes(1);

    /// <summary>
    /// <see cref="ExpirePendingAsync"/> at most once a minute per connection in this process, for callers on a request path:
    /// the first caller in each minute runs it, and the others return 0 at once without opening the database.
    /// </summary>
    public Task<int> ExpirePendingIfDueAsync(CancellationToken ct)
    {
        var name = settings.Value.ConnectionName;
        var now = Environment.TickCount64;
        while (true)
        {
            if (LastRequestExpiry.TryGetValue(name, out var last))
            {
                if (now - last < (long)RequestExpiryInterval.TotalMilliseconds) return Task.FromResult(0);
                if (LastRequestExpiry.TryUpdate(name, now, last)) break;
            }
            else if (LastRequestExpiry.TryAdd(name, now)) break;
        }
        return ExpirePendingAsync(ct);
    }

    /// <summary>Discard pending uploads during the account-key transition using its open transaction.</summary>
    public static Task<AttachmentPurge> ClearPendingAsync(DbConnection connection, DbTransaction transaction, CancellationToken ct)
        => DeleteLinksAsync(connection, transaction, "OWNER_ALIAS LIKE @pending", ct, ("@pending", AttachmentOwner.PendingPrefix + "%"));

    /// <summary>How many links one statement deletes: well inside every database's limit on parameters and IN lists.</summary>
    private const int DeleteBatch = 200;

    /// <summary>
    /// Deletes the links that <paramref name="where"/>, a condition on <c>APP_ATTACHMENT_LINK</c>, selects, with the files no link
    /// references any more, a batch of links per statement. Each link is deleted only while it still meets the condition, so one
    /// another request changed after it was selected, such as a pending file adopted meanwhile, keeps its link and so its file. The
    /// database's own write locking decides that race, at any isolation level.
    /// </summary>
    private static async Task<AttachmentPurge> DeleteLinksAsync(DbConnection connection, DbTransaction? transaction, string where, CancellationToken ct, params (string Name, object? Value)[] values)
    {
        var links = new List<(long Link, long Attachment)>();
        await using (var selected = Command(connection, transaction, $"SELECT LINK_ID, ATTACHMENT_ID FROM APP_ATTACHMENT_LINK WHERE {where}", values))
        await using (var reader = await selected.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct)) links.Add((reader.GetInt64(0), reader.GetInt64(1)));
        var deleted = 0; var files = 0; var bytes = 0L;
        foreach (var batch in links.Chunk(DeleteBatch))
        {
            // The link references its file, so the links go first.
            var linkIds = batch.Select((link, index) => ("@l" + index, (object?)link.Link)).ToArray();
            int removed;
            await using (var delete = Command(connection, transaction,
                $"DELETE FROM APP_ATTACHMENT_LINK WHERE LINK_ID IN ({string.Join(", ", linkIds.Select(p => p.Item1))}) AND ({where})", [.. linkIds, .. values]))
                removed = await delete.ExecuteNonQueryAsync(ct);
            if (removed == 0) continue;
            deleted += removed;
            var fileIds = batch.Select(link => link.Attachment).Distinct().Select((id, index) => ("@f" + index, (object?)id)).ToArray();
            var orphans = $"""
                ATTACHMENT_ID IN ({string.Join(", ", fileIds.Select(p => p.Item1))})
                AND NOT EXISTS (SELECT 1 FROM APP_ATTACHMENT_LINK l WHERE l.ATTACHMENT_ID = APP_ATTACHMENT.ATTACHMENT_ID)
                """;
            await using (var sum = Command(connection, transaction, "SELECT COALESCE(SUM(SIZE), 0) FROM APP_ATTACHMENT WHERE " + orphans, fileIds))
                bytes += Convert.ToInt64(await sum.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
            await using var file = Command(connection, transaction, "DELETE FROM APP_ATTACHMENT WHERE " + orphans, fileIds);
            files += await file.ExecuteNonQueryAsync(ct);
        }
        return new AttachmentPurge(deleted, files, bytes);
    }

    /// <summary>Lists active files, including changes made in the caller's transaction.</summary>
    public static Task<IReadOnlyList<AttachmentItem>> ListAsync(DbConnection connection, DbTransaction transaction, AttachmentOwner owner, CancellationToken ct)
        => ListAsync(connection, transaction, owner, null, ct);

    /// <summary>The owner's items (one when <paramref name="id"/> names one of its files), newest first.</summary>
    private static async Task<IReadOnlyList<AttachmentItem>> ListAsync(DbConnection connection, DbTransaction? transaction, AttachmentOwner owner, long? id, CancellationToken ct)
    {
        (string, object?)[] selection = id is null ? [("@alias", owner.Alias), ("@key", owner.Key)] : [("@alias", owner.Alias), ("@key", owner.Key), ("@id", id)];
        await using var command = Command(connection, transaction, """
            SELECT a.ATTACHMENT_ID, a.FILE_NAME, a.CONTENT_TYPE, a.SIZE, a.SHA256, l.PURPOSE, l.LABEL, l.NOTES, a.UPLOADED_BY, a.UPLOADED_AT, l.UPDATED_BY, l.UPDATED_AT
            FROM APP_ATTACHMENT_LINK l JOIN APP_ATTACHMENT a ON a.ATTACHMENT_ID = l.ATTACHMENT_ID
            WHERE l.OWNER_ALIAS = @alias AND l.OWNER_KEY = @key AND l.REMOVED_AT IS NULL
            """ + (id is null ? "" : " AND l.ATTACHMENT_ID = @id") + " ORDER BY l.LINK_ID DESC", selection);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var items = new List<AttachmentItem>();
        while (await reader.ReadAsync(ct))
            items.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetInt64(3), reader.GetString(4), Null(reader, 5), Null(reader, 6), Null(reader, 7),
                reader.GetString(8), reader.GetDateTime(9), reader.GetString(10), reader.GetDateTime(11)));
        return items;
    }

    /// <summary>
    /// Inserts a counted and hashed upload's file row from its stream. SQLite inserts a zero-filled blob of the file's length and
    /// writes the bytes into it in place; SQL Server takes the stream as a varbinary(max) parameter, which its client sends in
    /// pieces. PostgreSQL streams a binary parameter and Oracle streams into a temporary BLOB locator.
    /// </summary>
    private static async Task<long> InsertFileAsync(DbConnection connection, DbTransaction transaction, AttachmentUploadStream file, string by, DateTime now, CancellationToken ct)
    {
        var kind = DatabaseKinds.Of(connection);
        file.Rewind();
        if (kind == DatabaseDialect.Sqlite && connection is Microsoft.Data.Sqlite.SqliteConnection sqlite)
        {
            long id;
            await using (var command = Command(connection, transaction, """
                INSERT INTO APP_ATTACHMENT (FILE_NAME, CONTENT_TYPE, SIZE, SHA256, CONTENT, UPLOADED_BY, UPLOADED_AT)
                VALUES (@name, @type, @size, @hash, zeroblob(@size), @by, @now) RETURNING ATTACHMENT_ID
                """, ("@name", file.FileName), ("@type", file.ContentType), ("@size", file.Length), ("@hash", file.Sha256), ("@by", by), ("@now", now)))
                id = Convert.ToInt64(await command.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
            // ATTACHMENT_ID is the table's rowid, and the blob handle writes inside the connection's open transaction.
            await using (var blob = new Microsoft.Data.Sqlite.SqliteBlob(sqlite, "APP_ATTACHMENT", "CONTENT", id))
                await file.CopyToAsync(blob, ct);
            return id;
        }
        if (kind is DatabaseDialect.Oracle or DatabaseDialect.Oracle11g)
        {
            // ODP.NET binds a temporary OracleBlob locator. Write it in chunks and free it after the command consumes it.
            var type = connection.GetType().Assembly.GetType("Oracle.ManagedDataAccess.Types.OracleBlob", throwOnError: true)!;
            await using var blob = (Stream)Activator.CreateInstance(type, connection)!;
            await file.CopyToAsync(blob, ct);
            blob.Position = 0;
            return await InsertFileAsync(connection, transaction, file.FileName, file.ContentType, file.Length, file.Sha256, blob, by, now, ct);
        }
        return await InsertFileAsync(connection, transaction, file.FileName, file.ContentType, file.Length, file.Sha256, file.Content, by, now, ct);
    }

    private static async Task<long> InsertFileAsync(DbConnection connection, DbTransaction transaction, string fileName, string contentType, long size, string sha256,
        object content, string by, DateTime now, CancellationToken ct)
    {
        var kind = DatabaseKinds.Of(connection);
        var isOracle = kind is DatabaseDialect.Oracle or DatabaseDialect.Oracle11g;
        var sql = "INSERT INTO APP_ATTACHMENT (FILE_NAME, CONTENT_TYPE, SIZE, SHA256, CONTENT, UPLOADED_BY, UPLOADED_AT)"
            + (kind == DatabaseDialect.SqlServer ? " OUTPUT INSERTED.ATTACHMENT_ID" : "")
            + " VALUES (@name, @type, @size, @hash, @content, @by, @now)"
            + (kind == DatabaseDialect.SqlServer ? "" : isOracle ? " RETURNING ATTACHMENT_ID INTO @id" : " RETURNING ATTACHMENT_ID");
        await using var command = Command(connection, transaction, sql, ("@name", fileName), ("@type", contentType), ("@size", size),
            ("@hash", sha256), ("@content", content), ("@by", by), ("@now", now));
        if (!isOracle) return Convert.ToInt64(await command.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
        // Oracle hands a RETURNING value back through an output parameter, whose value may be the driver's own number type, so it is read as text.
        var id = command.CreateParameter();
        id.ParameterName = "p_id";
        id.DbType = DbType.Int64;
        id.Direction = ParameterDirection.Output;
        command.Parameters.Add(id);
        await command.ExecuteNonQueryAsync(ct);
        return long.Parse(Convert.ToString(id.Value, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture);
    }

    private async Task<DbConnection> OpenAsync(CancellationToken ct)
    {
        var name = settings.Value.ConnectionName;
        DbConnection connection;
        try { connection = connections.CreateConnection(name); }
        catch (InvalidOperationException error)
        {
            throw new AttachmentStoreException($"The attachments connection {name} is not registered. Register it through AddAppBlocks, or leave Attachments:Connection empty to use AppBlocksDb.", error, AttachmentStoreProblem.NotRegistered);
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException)
        {
            // A connection string the provider refuses to parse, or a folder for its file that cannot be made.
            throw new AttachmentStoreException($"The attachments connection {name} cannot be used: {error.Message}", error, AttachmentStoreProblem.Unavailable);
        }
        try
        {
            await connection.OpenAsync(ct);
            // The two tables are created in whichever database the connection opens, once per process, or found there already made by hand.
            await ApplicationDatabase.EnsureOrAcceptAsync(connection, Schema, Tables, ct);
            AttachmentRecordEvents.TablesEnsured(name);
            return connection;
        }
        catch (Exception error)
        {
            // Every way out disposes the connection, a cancelled open included; cancellation and the store's own refusal pass on unchanged.
            await connection.DisposeAsync();
            if (error is AttachmentStoreException or OperationCanceledException) throw;
            throw new AttachmentStoreException($"The attachments database through connection {name} is not available: {error.Message}", error,
                DatabaseInspector.Refusal(error) == DatabaseRefusal.None ? AttachmentStoreProblem.Unavailable : AttachmentStoreProblem.NotSetUp);
        }
    }

    /// <summary>Runs one store operation, so a refusal in its SQL reads like one on opening, and keeps the log to one line per problem.</summary>
    private async Task<T> GuardAsync<T>(bool write, Func<Task<T>> work)
    {
        var name = settings.Value.ConnectionName;
        try
        {
            var result = await work();
            // A read says nothing about a refused write, so only a write clears that one.
            if (Reported.TryGetValue(name, out var known) && (write || known != AttachmentStoreProblem.WritesRefused) && Reported.TryRemove(name, out _))
                logger.LogInformation("File uploads work again on connection {Connection}.", name);
            return result;
        }
        catch (AttachmentStoreException error) { throw Logged(error, name); }
        catch (DbException error)
        {
            var refusal = DatabaseInspector.Refusal(error);
            throw Logged(new AttachmentStoreException($"The attachments database through connection {name} refused the store: {error.Message}", error,
                refusal == DatabaseRefusal.None ? AttachmentStoreProblem.Failed : write && refusal == DatabaseRefusal.Denied ? AttachmentStoreProblem.WritesRefused : AttachmentStoreProblem.NotSetUp), name);
        }
    }

    private AttachmentStoreException Logged(AttachmentStoreException error, string name)
    {
        if (error.Problem == AttachmentStoreProblem.Failed) logger.LogWarning(error, "A file upload operation failed: {Problem}", error.Message);
        else if (!Reported.TryGetValue(name, out var known) || known != error.Problem)
        {
            Reported[name] = error.Problem;
            logger.LogWarning(error, "File uploads are off: {Problem} {Remedy} Forms and everything else keep working, and uploads return without a restart once this is done.", error.Message, error.Problem switch {
                AttachmentStoreProblem.Unsupported => "Set Attachments:Connection to AttachmentsDb, or to another SQLite, SQL Server, PostgreSQL or Oracle 12c connection.",
                AttachmentStoreProblem.NotRegistered => "Register that connection, or leave Attachments:Connection empty.",
                AttachmentStoreProblem.Unavailable => "Check the connection in Settings > AppBlocks > Connections.",
                _ => "Grant the permission or run the script shown in Settings > AppBlocks > Database setup.",
            });
        }
        return error;
    }

    private static DbCommand Command(DbConnection connection, DbTransaction? transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        var kind = DatabaseKinds.Of(connection);
        var isOracle = kind is DatabaseDialect.Oracle or DatabaseDialect.Oracle11g;
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = Sql(kind, sql);
        // Oracle binds by position unless told otherwise, and the store's SQL uses some parameters twice.
        if (isOracle) AurorisNet.AppBlocks.DataSources.OracleDialect.Instance.ConfigureCommand(command);
        foreach (var (name, value) in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = isOracle ? "p_" + name.TrimStart('@') : name;
            parameter.Value = value ?? DBNull.Value;
            // SQL Server needs to be told a blob is varbinary(max) and a time is datetime2, and Oracle that a blob is a BLOB rather than a RAW,
            // which holds 2000 bytes. SQLite and PostgreSQL bind by the value's type: a blob, and for PostgreSQL a UTC time as timestamptz.
            if (kind == DatabaseDialect.SqlServer && value is byte[] or Stream) { parameter.DbType = DbType.Binary; parameter.Size = -1; }
            else if (kind == DatabaseDialect.SqlServer && value is DateTime) parameter.DbType = DbType.DateTime2;
            else if (kind == DatabaseDialect.Postgres && value is Stream) parameter.DbType = DbType.Binary;
            else if (isOracle && value is byte[] or Stream && parameter.GetType().GetProperty("OracleDbType") is { CanWrite: true } type && type.PropertyType.IsEnum)
                type.SetValue(parameter, Enum.Parse(type.PropertyType, "Blob"));
            else if (isOracle && value is DateTime) parameter.DbType = DbType.DateTime;
            command.Parameters.Add(parameter);
        }
        return command;
    }

    /// <summary>
    /// The store's SQL, written once with <c>@name</c> parameters and unquoted names, as <paramref name="kind"/> runs it. PostgreSQL gets
    /// the two table names quoted, because its script creates them in capitals as the setup screen and its grants name them. Oracle gets
    /// <c>:name</c> parameters, and <c>SIZE</c>, a reserved word there, quoted as its script creates it. Neither database has been run
    /// against this store; the SQL follows each one's documentation.
    /// </summary>
    internal static string Sql(DatabaseDialect kind, string sql) => kind switch {
        DatabaseDialect.Postgres => TableNames().Replace(sql, "\"$0\""),
        DatabaseDialect.Oracle or DatabaseDialect.Oracle11g => SizeColumn().Replace(Parameters().Replace(sql, ":p_$1"), "\"SIZE\""),
        _ => sql,
    };

    [GeneratedRegex(@"\bAPP_ATTACHMENT(_LINK)?\b")]
    private static partial Regex TableNames();

    [GeneratedRegex(@"@(\w+)")]
    private static partial Regex Parameters();

    [GeneratedRegex(@"\bSIZE\b")]
    private static partial Regex SizeColumn();

    private static string? Null(DbDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static string? Trim(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>The attachments database cannot be used: the connection is missing or its database refuses the store.</summary>
public sealed class AttachmentStoreException(string message, Exception? inner = null, AttachmentStoreProblem problem = AttachmentStoreProblem.Failed) : Exception(message, inner)
{
    public AttachmentStoreProblem Problem { get; } = problem;

    /// <summary>Whether this needs an administrator, rather than being a failure that can pass.</summary>
    public bool NeedsSetup => Problem is AttachmentStoreProblem.NotSetUp or AttachmentStoreProblem.WritesRefused or AttachmentStoreProblem.Unsupported or AttachmentStoreProblem.NotRegistered;
}

/// <summary>The upload or adoption would exceed the owner's active file count or combined size.</summary>
public sealed class AttachmentQuotaException(string message, bool sizeExceeded) : InvalidOperationException(message)
{
    public bool SizeExceeded { get; } = sizeExceeded;
}

/// <summary>Why the attachments database cannot be used.</summary>
public enum AttachmentStoreProblem
{
    /// <summary>One operation failed for a reason that says nothing about the setup, such as a deadlock.</summary>
    Failed,
    /// <summary>The connection does not open.</summary>
    Unavailable,
    /// <summary>The connection names nothing registered.</summary>
    NotRegistered,
    /// <summary>The tables are missing and cannot be created, or cannot be read.</summary>
    NotSetUp,
    /// <summary>The tables can be read but this account may not write them.</summary>
    WritesRefused,
    /// <summary>The connection is a database type uploads do not run on.</summary>
    Unsupported,
}
