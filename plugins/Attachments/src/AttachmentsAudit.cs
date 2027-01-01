using AurorisNet.AppBlocks.Management;
using Umbraco.Cms.Core.Models;

namespace AurorisNet.AppBlocks.Attachments;

/// <summary>Writes the purges of removed files to Umbraco's audit log.</summary>
internal static class AttachmentsAudit
{
    internal static Task PurgedAsync(HttpContext? http, AttachmentPurge purged, int days) => http is null || purged.Links == 0 ? Task.CompletedTask
        : BackOfficeAudit.RecordAsync(http, AuditType.Delete, "AppBlocks attachments",
            FormattableString.Invariant($"Purged {purged.Files} file(s), {purged.Bytes} bytes, in {purged.Links} link(s) removed more than {days} day(s) before"));
}
