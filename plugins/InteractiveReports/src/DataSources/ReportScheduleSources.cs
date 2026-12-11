using System.Security.Claims;
using AurorisNet.AppBlocks.InteractiveReports.DataSources;
using AurorisNet.AppBlocks.InteractiveReports.Reports;
using AurorisNet.AppBlocks.Schedules;
using InteractiveReport.AspNetCore;
using Microsoft.AspNetCore.Authorization;

namespace AurorisNet.AppBlocks.InteractiveReports;

public sealed class ReportScheduleSources(PublishedReportCatalog catalog, IReportAccessPolicy? access = null,
    IServiceProvider? services = null, IAuthorizationService? authorization = null) : IScheduleSourceProvider
{
    public Task LoadAsync() => catalog.LoadAsync();
    public bool TryResolve(string alias, out ScheduleSource? source)
    {
        source = null;
        var node = AurorisNet.AppBlocks.Blocks.AppBlockValues.DocumentKey(alias) is { } key
            ? catalog.FindReportByKey(key) : catalog.ReportNodes.GetValueOrDefault(alias);
        if (node is null) return catalog.IsUnavailableReport(alias);
        if (node.DataSource is { } definition) source = new(node.Alias, definition, FromReport: true);
        return true;
    }
    public IReadOnlyList<string>? Columns(ScheduleSource source) => source.FromReport ? catalog.SourceColumns(source.Definition) : null;
    public bool AllowsAnonymousRead(ScheduleSource source) => !source.FromReport;
    public async ValueTask<bool> AuthorizeAsync(ScheduleSource source, ClaimsPrincipal user, CancellationToken ct = default)
    {
        if (!source.FromReport) return true;
        if (user.Identity?.IsAuthenticated != true || !catalog.ReportNodes.TryGetValue(source.Alias, out var node)) return false;
        if (access is not null)
        {
            var request = new InteractiveReportAuthorizationRequest {
                User = user, Action = InteractiveReportAction.Query,
                Resource = new InteractiveReportAuthorizationResource { ReportName = node.Alias },
                RequestServices = services!,
            };
            if (!await access.AuthorizeAsync(request, ct)) return false;
        }
        else if (node.MemberGroups is not null || node.Definition.Authorization is not null) return false;
        if (node.Definition.Authorization?.Policy is { Length: > 0 } policy && policy != ReportAdministratorRequirement.Policy
            && (authorization is null || !(await authorization.AuthorizeAsync(user, null, policy)).Succeeded))
            return false;
        return true;
    }
}
