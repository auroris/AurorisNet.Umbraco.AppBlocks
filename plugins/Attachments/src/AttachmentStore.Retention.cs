using System.Globalization;

namespace AurorisNet.AppBlocks.Attachments;

public sealed partial class AttachmentStore
{
    /// <summary>
    /// What <see cref="PurgeAsync"/> with the same date would delete now, counted without changing anything: the removed links,
    /// and the files and bytes no other link keeps. Open only once the tables exist, because opening the store creates them.
    /// </summary>
    internal Task<AttachmentPurge> PurgeableAsync(DateTime removedBefore, CancellationToken ct) => GuardAsync(write: false, async () =>
    {
        await using var connection = await OpenAsync(ct);
        int links;
        await using (var count = Command(connection, null,
            "SELECT COUNT(*) FROM APP_ATTACHMENT_LINK WHERE REMOVED_AT IS NOT NULL AND REMOVED_AT < @before", ("@before", removedBefore)))
            links = Convert.ToInt32(await count.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
        if (links == 0) return new AttachmentPurge(0, 0, 0);
        await using var files = Command(connection, null, """
            SELECT COUNT(*), COALESCE(SUM(a.SIZE), 0) FROM APP_ATTACHMENT a
            WHERE EXISTS (SELECT 1 FROM APP_ATTACHMENT_LINK l WHERE l.ATTACHMENT_ID = a.ATTACHMENT_ID AND l.REMOVED_AT IS NOT NULL AND l.REMOVED_AT < @before)
            AND NOT EXISTS (SELECT 1 FROM APP_ATTACHMENT_LINK k WHERE k.ATTACHMENT_ID = a.ATTACHMENT_ID AND (k.REMOVED_AT IS NULL OR k.REMOVED_AT >= @before))
            """, ("@before", removedBefore));
        await using var reader = await files.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return new AttachmentPurge(links, Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture), Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture));
    });
}
