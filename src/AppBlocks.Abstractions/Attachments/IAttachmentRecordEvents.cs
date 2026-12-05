using AurorisNet.AppBlocks.Forms;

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
