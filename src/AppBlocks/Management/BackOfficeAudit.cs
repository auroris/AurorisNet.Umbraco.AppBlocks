using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.Management;

/// <summary>
/// Writes what a backoffice User did on an AppBlocks screen to Umbraco's audit log, so that someone can later say who changed what. A
/// companion's management endpoints use it the same way. It records, and restricts nothing.
/// </summary>
public static class BackOfficeAudit
{
    /// <summary>The longest comment the audit log holds.</summary>
    private const int CommentLength = 255;

    /// <summary>
    /// Records the signed-in User's action. The comment names what was acted on, such as <c>Changed the connection "Orders"</c>. Never put
    /// a secret, a connection string, SQL or a value from a database in it.
    /// </summary>
    /// <param name="entity">The kind of thing acted on, as the log lists it, such as <c>AppBlocks connection</c>.</param>
    /// <remarks>The action has happened by then, so a failure to record it goes to the site's log and does not fail the request.</remarks>
    public static async Task RecordAsync(HttpContext http, AuditType type, string entity, string comment)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(entity);
        ArgumentException.ThrowIfNullOrWhiteSpace(comment);
        try
        {
            var user = http.RequestServices.GetRequiredService<IBackOfficeSecurityAccessor>().BackOfficeSecurity?.CurrentUser;
            if (user is null) return;
            await http.RequestServices.GetRequiredService<IAuditService>().AddAsync(type, user.Key, -1, entity, comment.Length > CommentLength ? comment[..(CommentLength - 1)] + "…" : comment);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(BackOfficeAudit))
                .LogError(error, "The audit log could not record: {Comment}", comment);
        }
    }
}
