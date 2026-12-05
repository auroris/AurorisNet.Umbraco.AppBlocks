using System.Collections.Concurrent;
using AurorisNet.AppBlocks.Forms;
using Microsoft.Extensions.Options;

namespace AurorisNet.AppBlocks.Attachments;

/// <summary>
/// Keeps the files stored under a record's key with the record: they are deleted when the forms layer deletes the record, and
/// files left under a key the database hands out again are deleted when a new record is created with it. A site whose upload
/// tables have never been created is left as it is, as the cleanup job leaves it: nothing can be stored there, and looking
/// never creates them.
/// </summary>
internal sealed class AttachmentRecordEvents(AttachmentStore store, AttachmentDatabaseSetup setup, IOptions<AttachmentSettings> settings,
    ILogger<AttachmentRecordEvents> logger) : IAttachmentRecordEvents
{
    /// <summary>
    /// Per connection: whether the upload tables were found, and when that was last looked at. Tables once found stay, so a
    /// connection that has them is never looked at again; one without them is looked at again after a minute.
    /// </summary>
    private static readonly ConcurrentDictionary<string, (bool Found, long At)> Tables = new(StringComparer.OrdinalIgnoreCase);

    private static readonly long LookAgainAfter = (long)TimeSpan.FromMinutes(1).TotalMilliseconds;

    /// <summary>The store has opened <paramref name="connection"/> with its tables ensured, so they are there from now on.</summary>
    internal static void TablesEnsured(string connection) => Tables[connection] = (true, Environment.TickCount64);

    public Task RecordCreatedAsync(IFormResource resource, string key, CancellationToken ct)
        // A resource that adopts the files sent ahead in its own create transaction has done so by now, and discards earlier
        // links there with AttachmentStore.AdoptIntoNewRecordAsync; purging here would delete the files it just adopted.
        => resource is ISubmittedAttachmentOwner ? Task.CompletedTask : PurgeAsync(resource, key, "created", ct);

    public Task RecordDeletedAsync(IFormResource resource, string key, CancellationToken ct) => PurgeAsync(resource, key, "deleted", ct);

    private async Task PurgeAsync(IFormResource resource, string key, string operation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(resource);
        if (string.IsNullOrWhiteSpace(key) || !await TablesExistAsync(ct)) return;
        var owner = AttachmentOwner.ForResource(resource, key);
        try
        {
            var purge = await store.PurgeOwnerAsync(owner.Alias, owner.Key, ct);
            if (purge.Links > 0)
                logger.LogInformation("Deleted {Links} attachment link(s) and {Files} file(s), {Bytes} bytes, stored under {Owner}/{Key}, whose record was {Operation}.",
                    purge.Links, purge.Files, purge.Bytes, owner.Alias, owner.Key, operation);
        }
        catch (AttachmentStoreException) { } // The store has logged it; the record's own operation stands.
    }

    private async Task<bool> TablesExistAsync(CancellationToken ct)
    {
        var name = settings.Value.ConnectionName;
        var now = Environment.TickCount64;
        if (Tables.TryGetValue(name, out var known) && (known.Found || now - known.At < LookAgainAfter)) return known.Found;
        bool found;
        try { found = (await setup.StatusAsync(ct)).Tables.All(table => table.State != "missing"); }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // A database that cannot be inspected now cannot be purged either; the store would report the same problem.
            logger.LogDebug(error, "The upload tables could not be looked at on connection {Connection}.", name);
            found = false;
        }
        Tables[name] = (found, now);
        return found;
    }
}
