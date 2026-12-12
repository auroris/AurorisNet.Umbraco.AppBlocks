using System.Security.Claims;
using InteractiveReport.AspNetCore;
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
        return await ReportAccessRules.AuthorizeAsync(request, this, reportOptions.CurrentValue.IdentityClaim, MayReadAsync, cancellationToken);
    }

    /// <summary>
    /// Whether a signed-in account that is not a report administrator may read the report: never one of the engine's own (<c>__</c>) or
    /// one kept for administrators, only by its Members for a report definition node set to Specific groups, and otherwise yes.
    /// </summary>
    private async Task<bool> MayReadAsync(string name, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        if (name.StartsWith("__", StringComparison.Ordinal)) return false;
        await definitions.LoadAsync();
        if (definitions.Reports.TryGetValue(name, out var report) && report.Authorization?.Policy == ReportAdministratorRequirement.Policy) return false;
        return definitions.ReportNodes.GetValueOrDefault(name)?.MemberGroups is not { } picked
            || memberGroups is not null && users is not null && await DataSourceQueries.ResolveReaderAsync(users, user, cancellationToken) is { IsAnonymous: false } reader
                && (await MemberGroupNamesAsync(memberGroups, picked)).Any(reader.IsInMemberGroup);
    }

    /// <inheritdoc cref="ReportAccessRules.OwnerKey"/>
    public static string? OwnerKey(ClaimsPrincipal principal, string? identityClaim = null)
        => ReportAccessRules.OwnerKey(principal, identityClaim);
}
