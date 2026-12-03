using AurorisNet.AppBlocks.DataSources;

namespace AurorisNet.AppBlocks.Schedules;

/// <summary>A schedule's source resolved to the data source it reads: the alias an editor wrote and the definition to query.</summary>
/// <param name="FromReport">True when the alias named a published report definition rather than the data source itself.</param>
public sealed record ScheduleSource(string Alias, DataSourceDefinition Definition, bool FromReport);

/// <summary>
/// Resolves the aliases a Schedule block names. A source is a published report definition that selects a data source,
/// or a data source; both are read through the data source engine, so the source's read groups, row restriction and
/// policies decide what a person sees. A report definition with inline SQL is not accepted: its own authorization lives
/// in the report, which this path would not apply.
/// </summary>
public interface IScheduleSourceProvider
{
    Task LoadAsync() => Task.CompletedTask;
    bool TryResolve(string alias, out ScheduleSource? source);
    IReadOnlyList<string>? Columns(ScheduleSource source);
}
