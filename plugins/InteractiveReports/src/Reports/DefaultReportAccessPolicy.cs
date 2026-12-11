using System.Security.Claims;
using InteractiveReport.AspNetCore;
using InteractiveReport.Core.Identity;
using Microsoft.Extensions.Options;
using AurorisNet.AppBlocks.Authentication;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.InteractiveReports.DataSources;
using AurorisNet.AppBlocks.InteractiveReports.Setup;
using AurorisNet.AppBlocks.DataSources;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.InteractiveReports.Reports;

/// <summary>
/// What an anonymous visitor may do with a report, for a policy to apply first: a report block on a page that let them in may
/// be viewed, queried and exported, and its saved views list as nothing. Everything else is refused, including every
/// report that is not a block, whatever its name or policy. The definition store has already refused the block for a page with Public Access.
/// </summary>
public static class AnonymousReportAccess
{
    public static bool Allows(InteractiveReportAuthorizationRequest request)
        => AppBlockContent.ParseBlockName(request.Resource.SourceReportName ?? request.Resource.ReportName, out _, out _)
            && request.Action is InteractiveReportAction.ViewReport or InteractiveReportAction.Query or InteractiveReportAction.Export or InteractiveReportAction.ListSavedReports;
}

/// <summary>Uses native backoffice groups; member identities never acquire administrator access by matching email.</summary>
public sealed class DefaultReportAccessPolicy(ApplicationAccessPolicy access, IOptions<AppBlocksOptions> settings,
    PublishedReportCatalog definitions, IOptionsMonitor<InteractiveReportOptions> reportOptions,
    IDataSourceUserResolver? users = null, IMemberGroupService? memberGroups = null) : IReportAccessPolicy
{
    /// <summary>
    /// The names of the Member groups a member group picker's value holds: group ids or keys, separated by commas. A group deleted
    /// since it was picked names nobody.
    /// </summary>
    internal static Task<IReadOnlyList<string>> MemberGroupNamesAsync(IMemberGroupService groups, string picked)
        => MemberGroupNames.ResolveAsync(groups, picked);

    public async Task<bool> IsAdministratorAsync(ClaimsPrincipal principal)
    {
        var user = await access.ActiveUserAsync(principal);
        return user is not null
            && user.Groups.Any(group => group.Alias.Equals(Constants.Security.AdminGroupAlias, StringComparison.OrdinalIgnoreCase)
                || group.Alias.Equals(ReportAdministratorGroup.Alias, StringComparison.OrdinalIgnoreCase)
                || settings.Value.ReportAdministratorGroups.Contains(group.Alias, StringComparer.OrdinalIgnoreCase));
    }

    public async ValueTask<bool> AuthorizeAsync(InteractiveReportAuthorizationRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (request.User.Identity?.IsAuthenticated != true) return AnonymousReportAccess.Allows(request);
        if (AppBlockContent.ParseBlockName(request.Resource.ReportName, out _, out _)
            && request.Action == InteractiveReportAction.SelectDefaultReport) return false;
        if (!await DataSourceReportAccess.MayAccessSavedViewAsync(request, cancellationToken)) return false;
        var admin = await IsAdministratorAsync(request.User);
        var saved = request.Resource.SavedReport;
        var owner = saved is not null && OwnerKey(request.User, reportOptions.CurrentValue.IdentityClaim) is { } id && saved.Owner == id;
        var name = request.Resource.SourceReportName ?? request.Resource.ReportName;
        if (request.Action is InteractiveReportAction.ViewReport or InteractiveReportAction.Query or InteractiveReportAction.Export
            or InteractiveReportAction.ListSavedReports or InteractiveReportAction.CreateSavedReport)
            return admin || await MayReadAsync(request.User, name, cancellationToken);
        // A saved view shows the report's rows, so someone who may no longer read the report, such as a Member removed from its
        // groups, keeps no way into it through their own views or the shared ones.
        return request.Action switch
        {
            InteractiveReportAction.ReadSavedReport => admin || (owner || saved is { IsGlobal: true } or { IsDefault: true }) && await MayReadAsync(request.User, name, cancellationToken),
            InteractiveReportAction.UpdateSavedReport or InteractiveReportAction.DeleteSavedReport => admin || owner && await MayReadAsync(request.User, name, cancellationToken),
            _ => admin,
        };
    }

    /// <summary>
    /// Whether a signed-in account that is not a report administrator may read the report: never one of the engine's own (<c>__</c>) or
    /// one kept for administrators, only by its Members for a report definition node set to Specific groups, and otherwise yes.
    /// </summary>
    private async Task<bool> MayReadAsync(ClaimsPrincipal user, string name, CancellationToken cancellationToken)
    {
        if (name.StartsWith("__", StringComparison.Ordinal)) return false;
        await definitions.LoadAsync();
        if (definitions.Reports.TryGetValue(name, out var report) && report.Authorization?.Policy == ReportAdministratorRequirement.Policy) return false;
        return definitions.ReportNodes.GetValueOrDefault(name)?.MemberGroups is not { } picked
            || memberGroups is not null && users is not null && await DataSourceQueries.ResolveReaderAsync(users, user, cancellationToken) is { IsAnonymous: false } reader
                && (await MemberGroupNamesAsync(memberGroups, picked)).Any(reader.IsInMemberGroup);
    }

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
}
