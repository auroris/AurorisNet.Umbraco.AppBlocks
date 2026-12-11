using AurorisNet.AppBlocks.Forms;
using Microsoft.Extensions.Logging;

namespace AurorisNet.AppBlocks.Attachments;

/// <summary>
/// Told by the forms layer when it has created or deleted a record, so the files stored under the record's key follow the
/// record. The Attachments plugin implements it; without that plugin nothing is registered and nothing is called. Both are
/// called after the resource's own create or delete has succeeded. A failure is the implementation's to log: it never undoes
/// or fails the record's operation.
/// </summary>
public interface IAttachmentRecordEvents
{
    /// <summary>
    /// A record was created with <paramref name="key"/>. Files still stored under that key belonged to an earlier record that
    /// was deleted and whose key the database has handed out again; a new record cannot own them, so they are deleted before
    /// the files sent ahead for the new record join it.
    /// </summary>
    Task RecordCreatedAsync(IFormResource resource, string key, CancellationToken ct);

    /// <summary>A record was deleted: its files are deleted with their links.</summary>
    Task RecordDeletedAsync(IFormResource resource, string key, CancellationToken ct);
}

/// <summary>Dispatches committed record deletions to the installed attachment services.</summary>
public static class AttachmentRecordNotifications
{
    public static async Task NotifyDeletedAsync(IFormResource resource, IReadOnlyList<string> keys, IEnumerable<IAttachmentRecordEvents> handlers, Microsoft.Extensions.Logging.ILogger logger)
    {
        foreach (var key in keys)
            foreach (var handler in handlers)
            {
                // The delete is committed even if the originating request disconnects.
                try { await handler.RecordDeletedAsync(resource, key, CancellationToken.None); }
                catch (Exception error) { logger.LogError(error, "The files of {Resource}/{Key} could not be deleted with the record.", resource.Alias, key); }
            }
    }
}
