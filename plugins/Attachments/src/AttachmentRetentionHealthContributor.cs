using System.Globalization;
using AurorisNet.AppBlocks.Databases;
using Microsoft.Extensions.Options;

namespace AurorisNet.AppBlocks.Attachments;

/// <summary>
/// Removed files past <see cref="AttachmentSettings.RetentionDays"/> on the Application blocks health check, with a button that
/// purges them through the same store operation as the management API's attachments purge. It looks at the upload tables the way
/// the Database setup screen does first, so a site where no upload has created them is left exactly as it is: nothing to purge.
/// </summary>
internal sealed class AttachmentRetentionHealthContributor(AttachmentDatabaseSetup setup, AttachmentStore store, IOptions<AttachmentSettings> settings,
    IHttpContextAccessor? http = null)
    : IAppBlocksHealthReporter
{
    internal const string PurgeAlias = "purge";

    public string Label => "Removed attachments";

    public async Task<IReadOnlyList<AppBlocksHealthLine>> ReportAsync(CancellationToken ct)
    {
        if (await NotSetUpAsync(ct) is { } line) return [line];
        var days = settings.Value.RetentionDays;
        AttachmentPurge due;
        try { due = await store.PurgeableAsync(Before(days), ct); }
        catch (AttachmentStoreException error)
        {
            return [new(AppBlocksHealthSeverity.Error, $"Could not count removed files: {error.Message} See File uploads in Settings → AppBlocks → Database setup.")];
        }
        if (due.Links == 0) return [];
        return [new(AppBlocksHealthSeverity.Warning,
            $"Uploads removed more than {Days(days)} ago (Attachments:RetentionDays) are still stored: {Files(due.Files)}, {Bytes(due.Bytes)}, in {Links(due.Links)}. "
                + "Purge removed files deletes them for good.",
            [new AppBlocksHealthAction(PurgeAlias, "Purge removed files",
                $"Deletes the files removed more than {Days(days)} ago (Attachments:RetentionDays), as the attachments purge in the management API does. This cannot be undone.")])];
    }

    public async Task<AppBlocksHealthLine> ExecuteActionAsync(string alias, CancellationToken ct)
    {
        if (alias != PurgeAlias) return new(AppBlocksHealthSeverity.Error, "This check offers no such action. Run the check again.");
        if (await NotSetUpAsync(ct) is { } line) return line;
        var days = settings.Value.RetentionDays;
        try
        {
            var purged = await store.PurgeAsync(Before(days), ct);
            await AttachmentsAudit.PurgedAsync(http?.HttpContext, purged, days);
            return new(AppBlocksHealthSeverity.Information, purged.Links == 0
                ? $"Nothing was removed more than {Days(days)} ago, so nothing was purged."
                : $"Purged {Files(purged.Files)}, {Bytes(purged.Bytes)}, in {Links(purged.Links)} removed more than {Days(days)} ago.");
        }
        catch (AttachmentStoreException error)
        {
            return new(AppBlocksHealthSeverity.Error, $"The purge failed: {error.Message}");
        }
    }

    /// <summary>The line to show instead of counting while the upload tables do not exist or cannot be reached; null when they can be counted.</summary>
    private async Task<AppBlocksHealthLine?> NotSetUpAsync(CancellationToken ct)
    {
        var status = await setup.StatusAsync(ct);
        if (status.State is DatabaseFeatureState.Unreachable or DatabaseFeatureState.Unsupported)
            return new(AppBlocksHealthSeverity.Information, "Nothing to purge while File uploads cannot be used. Its line below says why.");
        if (status.Tables.Any(table => table.State == "missing"))
            return new(AppBlocksHealthSeverity.Information, "Nothing to purge: no file has been uploaded on this site yet.");
        return null;
    }

    private static DateTime Before(int days) => DateTime.UtcNow.AddDays(-days);

    private static string Days(int days) => days == 1 ? "1 day" : $"{days.ToString(CultureInfo.InvariantCulture)} days";

    private static string Files(int files) => files == 1 ? "1 file" : $"{files.ToString("N0", CultureInfo.InvariantCulture)} files";

    private static string Links(int links) => links == 1 ? "1 removed link" : $"{links.ToString("N0", CultureInfo.InvariantCulture)} removed links";

    private static string Bytes(long bytes) => bytes == 1 ? "1 byte" : $"{bytes.ToString("N0", CultureInfo.InvariantCulture)} bytes";
}
