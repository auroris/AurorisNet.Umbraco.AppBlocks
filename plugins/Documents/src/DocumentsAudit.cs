using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.Documents;

/// <summary>Writes what a backoffice User did with this plugin's settings or data to Umbraco's audit log.</summary>
internal static class DocumentsAudit
{
    /// <summary>Records the signed-in User's action, which has happened by then: a failure to record it goes to the log and fails nothing.</summary>
    internal static async Task RecordAsync(HttpContext? http, AuditType type, string entity, string comment)
    {
        if (http?.RequestServices is not { } services) return;
        try
        {
            if (services.GetService<IBackOfficeSecurityAccessor>()?.BackOfficeSecurity?.CurrentUser is not { } user) return;
            await services.GetRequiredService<IAuditService>().AddAsync(type, user.Key, -1, entity, comment[..Math.Min(comment.Length, 255)]);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DocumentsAudit)).LogError(error, "The audit log could not record: {Comment}", comment);
        }
    }
}
