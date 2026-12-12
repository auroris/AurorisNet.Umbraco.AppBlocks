using System.Security.Claims;
using AurorisNet.AppBlocks.Authentication;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.InteractiveReports.DataSources;
using InteractiveReport.AspNetCore;
using InteractiveReport.Core.Identity;

namespace AurorisNet.AppBlocks.InteractiveReports.Reports;

/// <summary>Common action and ownership rules. The host decides who administers and reads reports.</summary>
public static class ReportAccessRules
{
    /// <summary>
    /// The one identity a saved view belongs to, the same the engine resolves: the Member when a Member is signed in, otherwise
    /// the backoffice User, whichever order the principal lists them in; another signed-in identity a host adds counts last. The
    /// key is read through <paramref name="identityClaim"/> (<c>InteractiveReport:IdentityClaim</c>), as the engine stores owners.
    /// </summary>
    public static string? OwnerKey(ClaimsPrincipal principal, string? identityClaim = null)
    {
        var member = ApplicationAccessPolicy.MemberIdentity(principal);
        var backoffice = ApplicationAccessPolicy.BackOfficeIdentity(principal);
        if (member is not null && string.IsNullOrWhiteSpace(identityClaim))
            return ReportIdentity.Resolve(member, ApplicationAccessPolicy.AccountKeyClaim);
        if (member is null && backoffice is not null && (string.IsNullOrWhiteSpace(identityClaim) || identityClaim == ApplicationAccessPolicy.AccountKeyClaim))
        {
            if (Guid.TryParse(backoffice.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var key)
                || Guid.TryParse(backoffice.FindFirst(ApplicationAccessPolicy.AccountKeyClaim)?.Value, out key)) return key.ToString("D");
            return null;
        }
        return ReportIdentity.Resolve(member ?? backoffice ?? principal.Identities.FirstOrDefault(identity => identity.IsAuthenticated), identityClaim);
    }

    public static async ValueTask<bool> AuthorizeAsync(InteractiveReportAuthorizationRequest request,
        IReportAccessPolicy policy, string? identityClaim, Func<string, ClaimsPrincipal, CancellationToken, Task<bool>> canRead,
        CancellationToken cancellationToken)
    {
        if (request.User.Identity?.IsAuthenticated != true) return false;
        if (request.Action == InteractiveReportAction.SelectDefaultReport
            && AppBlockContent.ParseBlockName(request.Resource.ReportName, out _, out _)) return false;
        if (!await DataSourceReportAccess.MayAccessSavedViewAsync(request, cancellationToken)) return false;
        if (await policy.IsAdministratorAsync(request.User)) return true;

        var saved = request.Resource.SavedReport;
        var owner = saved is not null && OwnerKey(request.User, identityClaim) is { } id && saved.Owner == id;
        var allowed = request.Action switch
        {
            InteractiveReportAction.ViewReport or InteractiveReportAction.Query or InteractiveReportAction.Export
                or InteractiveReportAction.ListSavedReports or InteractiveReportAction.CreateSavedReport => true,
            InteractiveReportAction.ReadSavedReport => owner || saved is { IsGlobal: true } or { IsDefault: true },
            InteractiveReportAction.UpdateSavedReport or InteractiveReportAction.DeleteSavedReport => owner,
            _ => false,
        };
        // An owner or reader of a shared view still needs current access to the underlying report.
        return allowed && await canRead(request.Resource.SourceReportName ?? request.Resource.ReportName, request.User, cancellationToken);
    }
}
