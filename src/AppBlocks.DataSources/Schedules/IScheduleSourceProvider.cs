using System.Security.Claims;
using AurorisNet.AppBlocks.DataSources;

namespace AurorisNet.AppBlocks.Schedules;

/// <summary>A schedule's source resolved to the data source it reads: the alias an editor wrote and the definition to query.</summary>
/// <param name="FromReport">True when the alias named a published report definition rather than the data source itself.</param>
public sealed record ScheduleSource(string Alias, DataSourceDefinition Definition, bool FromReport);

/// <summary>
/// Resolves the aliases a Schedule block names. A source is a published report definition that selects a data source,
/// or a data source; both are read through the data source engine, so the source's read groups, row restriction and
/// policies decide what a person sees, and a report definition's own access rules decide first. A report definition with
/// inline SQL is not accepted: its query runs only in the report engine.
/// </summary>
public interface IScheduleSourceProvider
{
    Task LoadAsync() => Task.CompletedTask;
    bool TryResolve(string alias, out ScheduleSource? source);
    IReadOnlyList<string>? Columns(ScheduleSource source);
    bool AllowsAnonymousRead(ScheduleSource source) => !source.FromReport;
    ValueTask<bool> AuthorizeAsync(ScheduleSource source, ClaimsPrincipal user, CancellationToken ct = default)
        => ValueTask.FromResult(!source.FromReport || user.Identity?.IsAuthenticated == true);
}
