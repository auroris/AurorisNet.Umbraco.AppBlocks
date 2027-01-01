using System.Security.Claims;
using Microsoft.Extensions.Options;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;

namespace AurorisNet.AppBlocks.Schedules;

public sealed class ScheduleSources(PublishedDataCatalog catalog, DataSourceRuntime runtime, IEnumerable<IScheduleSourceProvider>? providers = null)
{
    public async Task LoadAsync()
    {
        await catalog.LoadAsync();
        foreach (var provider in providers ?? []) await provider.LoadAsync();
    }
    public ScheduleSource? Resolve(string? alias)
    {
        if (string.IsNullOrWhiteSpace(alias)) return null;
        alias = alias.Trim();
        foreach (var provider in providers ?? []) if (provider.TryResolve(alias, out var source)) return source;
        return catalog.ResolveSource(alias) is { } definition ? new(definition.Alias, definition, FromReport: false) : null;
    }

    /// <summary>
    /// The names a source's rows carry, column names and field aliases, read from the schema: the catalogue's columns for a
    /// report definition, the data source's plan otherwise. Null when the schema cannot be read right now.
    /// </summary>
    public IReadOnlyList<string>? Columns(ScheduleSource source)
    {
        foreach (var provider in providers ?? []) if (provider.Columns(source) is { } columns) return columns;
        var query = runtime.PrepareQuery(source.Definition);
        return query?.FieldColumns.SelectMany(column => new[] { column.Column, column.Field }).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>What publishing asks about an alias: null for no such source, a schema without columns when it cannot be read.</summary>
    public ScheduleValidation.SourceSchema? Schema(string alias) => Resolve(alias) is { } source ? new(Columns(source)) : null;

    internal bool AllowsAnonymousRead(ScheduleSource source) =>
        !source.FromReport && (providers ?? []).All(provider => provider.AllowsAnonymousRead(source));

    internal async Task AuthorizeAsync(ScheduleSource source, ClaimsPrincipal user, CancellationToken ct = default)
    {
        if (source.FromReport && user.Identity?.IsAuthenticated != true) throw new UnauthorizedAccessException();
        foreach (var provider in providers ?? [])
            if (!await provider.AuthorizeAsync(source, user, ct)) throw new UnauthorizedAccessException();
    }
}

/// <summary>Both query results, or the short message the block shows instead of them.</summary>
public sealed record ScheduleData(DataSourceQueryResult? Rows, DataSourceQueryResult? Bars, string? Problem)
{
    public static ScheduleData Failed(string problem) => new(null, null, problem);
}

/// <summary>
/// Reads a schedule's rows and bars for the current visitor, through <see cref="DataSourceQueries"/> like a list of
/// values or a paper report. A source that cannot be read becomes a message in the page's language, never a failed page,
/// and the reason goes to the log: it can quote the database driver, which a visitor has no use for.
/// </summary>
public sealed class ScheduleQueries(ScheduleSources sources, DataSourceQueries queries, ILogger<ScheduleQueries> logger, IOptions<ScheduleOptions> options)
{
    /// <summary>Both sources must allow anonymous reads; policies are still checked when they are queried.</summary>
    public async Task<bool> AllowsAnonymousReadAsync(ScheduleSettings settings)
    {
        await sources.LoadAsync();
        return sources.Resolve(settings.RowsSource) is { } rows
        && sources.Resolve(settings.BarsSource) is { } bars
        && sources.AllowsAnonymousRead(rows) && sources.AllowsAnonymousRead(bars)
        && queries.AllowsAnonymousRead(rows.Definition) && queries.AllowsAnonymousRead(bars.Definition);
    }

    /// <summary>The defaults of <see cref="ScheduleOptions.MaxRows"/> and <see cref="ScheduleOptions.MaxBars"/>: rows beyond them are a problem the editor must narrow, not a slower page.</summary>
    public const int MaxRows = 2000;
    public const int MaxBars = 5000;

    public Task<ScheduleData> LoadAsync(ScheduleSettings settings, ScheduleWindow window, ClaimsPrincipal person, Guid page, Guid block,
        IReadOnlyDictionary<string, string>? parameters, CancellationToken ct)
        => LoadAsync(settings, window, person, page, block, parameters, VisitorText.Text, ct);

    /// <summary>The same with the texts of the page being rendered, which a site's dictionary can reword.</summary>
    internal async Task<ScheduleData> LoadAsync(ScheduleSettings settings, ScheduleWindow window, ClaimsPrincipal person, Guid page, Guid block,
        IReadOnlyDictionary<string, string>? parameters, AppBlocksText text, CancellationToken ct)
    {
        await sources.LoadAsync();
        if (sources.Resolve(settings.RowsSource) is not { } rows)
            return ScheduleData.Failed(settings.RowsSource.Length == 0 ? text["scheduleNoRowsSource", "This schedule has no rows source."] : Unknown(settings.RowsSource));
        if (sources.Resolve(settings.BarsSource) is not { } bars)
            return ScheduleData.Failed(settings.BarsSource.Length == 0 ? text["scheduleNoBarsSource", "This schedule has no bars source."] : Unknown(settings.BarsSource));
        var bound = window.Parameters(parameters);
        try
        {
            await sources.AuthorizeAsync(rows, person, ct);
            await sources.AuthorizeAsync(bars, person, ct);
            var limits = options.Value;
            var columns = window.Columns;
            const int maximumCells = 50_000;
            if (columns is <= 0 or > maximumCells) return ScheduleData.Failed(text["scheduleTooManyColumns", "Select a valid schedule window with fewer columns."]);
            var rowData = await queries.QueryAsync(rows.Definition, Context(rows), Math.Min(limits.MaxRows, maximumCells / columns), ct);
            var barData = await queries.QueryAsync(bars.Definition, Context(bars), limits.MaxBars, ct);
            return new(rowData, barData, null);
        }
        catch (UnauthorizedAccessException) { return ScheduleData.Failed(text["scheduleDenied", "You do not have access to this schedule's data."]); }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogWarning(error, "Schedule block {Block} on page {Page} could not read {Rows} and {Bars}.", block, page, settings.RowsSource, settings.BarsSource);
            return ScheduleData.Failed(error is DataSourceRowLimitException
                ? text["scheduleTooMuchData", "This schedule has more data than it can show. Ask an administrator to narrow it."]
                : text["scheduleUnavailable", "The schedule's data is not available right now. Try again later or ask an administrator."]);
        }

        FormExecutionContext Context(ScheduleSource source) => new(person, page, block, source.Definition.ComputeFingerprint(), Parameters: bound);
        string Unknown(string alias) => text["scheduleUnknownSource", "This schedule's source {0} is not published."].Replace("{0}", alias, StringComparison.Ordinal);
    }
}

/// <summary>
/// Publish-time checks of a Schedule block, apart from Umbraco: the sources exist and carry the expected columns, and
/// the settings are within range. <c>columnsOf</c> answers for an alias with the source's column names, with a schema
/// whose columns are null when it cannot be read, or null when the alias names no source; a null function, as in a
/// validator without a catalogue, skips the source checks.
/// </summary>
public static class ScheduleValidation
{
    public sealed record SourceSchema(IReadOnlyList<string>? Columns);

    /// <param name="options">The site's limits; the defaults when null.</param>
    public static IReadOnlyList<string> Validate(ScheduleSettings settings, Func<string, SourceSchema?>? columnsOf, string? scaleText = null, ScheduleOptions? options = null)
    {
        var errors = new List<string>();
        Source("rows", settings.RowsSource, ScheduleSettings.RowColumns);
        Source("bars", settings.BarsSource, ScheduleSettings.BarColumns);
        var maxDays = (options ?? ScheduleOptions.Default).MaxDays;
        if (settings.DaysBefore < 0 || settings.DaysBefore > maxDays || settings.DaysAfter < 0 || settings.DaysAfter > maxDays)
            errors.Add($"The schedule's days before and after today must be whole numbers from 0 to {maxDays}.");
        if (ScheduleSettings.ParseScale(scaleText) is null) errors.Add($"The schedule's columns must be {ScheduleSettings.DaysOption} or {ScheduleSettings.HoursOption}.");
        if (!string.IsNullOrWhiteSpace(settings.LinkTemplate) && Blocks.AppBlockField.LinkProblem(settings.LinkTemplate) is { } linkProblem)
            errors.Add(linkProblem);
        return errors;

        void Source(string role, string alias, string[] expected)
        {
            if (alias.Length == 0) { errors.Add($"Select the schedule's {role} source: a published report definition that selects a data source, or a published data source."); return; }
            if (columnsOf is null) return;
            var schema = columnsOf(alias);
            if (schema is null) { errors.Add($"The schedule's {role} source '{alias}' is not a published report definition with a data source or a published data source."); return; }
            if (schema.Columns is null) { errors.Add($"The schedule's {role} source '{alias}' cannot read its database schema."); return; }
            var missing = ScheduleColumns.Missing(expected, schema.Columns);
            if (missing.Count > 0)
                errors.Add($"The schedule's {role} source '{alias}' has no column {string.Join(", ", missing)}; its rows need {Join(expected)}, in any letter case.");
        }
    }

    private static string Join(string[] names) => string.Join(", ", names[..^1]) + " and " + names[^1];
}
