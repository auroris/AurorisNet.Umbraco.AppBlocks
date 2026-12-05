namespace AurorisNet.AppBlocks.Databases;

/// <summary>How a line of the Application blocks health check reads: information, a warning or an error.</summary>
public enum AppBlocksHealthSeverity
{
    Information = 0,
    Warning = 1,
    Error = 2,
}

/// <summary>
/// A button a contributor offers beside one of its lines. <see cref="Alias"/> need only be unique within the contributor; the
/// health check passes it back to that contributor's <see cref="IAppBlocksHealthReporter.ExecuteActionAsync"/>.
/// </summary>
public sealed class AppBlocksHealthAction(string alias, string name, string description)
{
    public string Alias { get; } = alias;

    /// <summary>The button's text.</summary>
    public string Name { get; } = name;

    /// <summary>What the button does, shown before it runs.</summary>
    public string Description { get; } = description;
}

/// <summary>
/// One line of a contributor's report. The message is plain text: the health check puts the contributor's label in front of it
/// and HTML-encodes it, so it should name the setting or screen that fixes what it reports.
/// </summary>
public sealed class AppBlocksHealthLine(AppBlocksHealthSeverity severity, string message, IReadOnlyList<AppBlocksHealthAction>? actions = null)
{
    public AppBlocksHealthSeverity Severity { get; } = severity;

    public string Message { get; } = message;

    public IReadOnlyList<AppBlocksHealthAction> Actions { get; } = actions ?? [];
}

/// <summary>
/// A health contributor whose lines each carry their own severity and may offer actions. The health check reads
/// <see cref="ReportAsync"/> instead of <see cref="IAppBlocksHealthContributor.ProblemsAsync"/>: each line is shown on its own,
/// and an empty report reads as ready. It runs an action only for a User who passes the AppBlocks administrator policy, and only
/// on the contributor that offered it. Neither method should throw for a problem it can describe: a failure is a line too.
/// </summary>
public interface IAppBlocksHealthReporter : IAppBlocksHealthContributor
{
    /// <summary>The contributor's lines. Empty means ready.</summary>
    Task<IReadOnlyList<AppBlocksHealthLine>> ReportAsync(CancellationToken ct);

    /// <summary>
    /// Runs one of the actions this contributor offered and says what it did. An <see cref="AppBlocksHealthSeverity.Information"/>
    /// answer shows as success. A contributor that offers no actions need not implement it.
    /// </summary>
    Task<AppBlocksHealthLine> ExecuteActionAsync(string alias, CancellationToken ct)
        => Task.FromResult(new AppBlocksHealthLine(AppBlocksHealthSeverity.Error, "This check offers no such action. Run the check again."));

    /// <summary>The report's warnings and errors, for a reader that knows only problem strings.</summary>
    async Task<IEnumerable<string>> IAppBlocksHealthContributor.ProblemsAsync(CancellationToken ct)
        => (await ReportAsync(ct)).Where(line => line.Severity != AppBlocksHealthSeverity.Information).Select(line => line.Message).ToArray();
}
