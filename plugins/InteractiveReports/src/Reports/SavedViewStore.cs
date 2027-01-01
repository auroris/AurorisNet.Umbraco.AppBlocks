using AurorisNet.AppBlocks.Blocks;
using System.Collections.Concurrent;
using System.Data.Common;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.Databases;
using InteractiveReport.Core.Execution;
using InteractiveReport.Core.Model;
using InteractiveReport.Core.SavedReports;

namespace AurorisNet.AppBlocks.InteractiveReports.Reports;

/// <summary>
/// The saved-report store as the report engine sees it on an AppBlocks site. Reports must not depend on their saved views:
/// the engine asks the store for a report's default view before showing any report, and fails the report when that
/// throws. Here, while the table cannot be used, reads answer as an empty store, so a report opens on its own definition,
/// and the definition store hides saving. Whether the table can be used is asked afresh until it can, so a grant or a
/// script takes effect on the next request, and the reason is logged once, with what to do. Requests that ask at the same
/// time share one look, and a connection that cannot be opened is not tried again for a few seconds. A report block's saved
/// views answer the same way to an anonymous visitor: they belong to accounts, and such a visitor has none.
/// </summary>
public sealed class SavedViewStore(ISavedReportStore inner, ConnectionCatalog catalog, IReportConnectionFactory connections, ILogger<SavedViewStore> logger,
    IHttpContextAccessor? http = null, TimeProvider? time = null) : ISavedReportStore
{
    /// <summary>How long a create that was allowed and still failed, as an Oracle quota makes it, waits for its next try. A host that gives the engine its logger gets its error lines from each try.</summary>
    private static readonly TimeSpan CreateRetry = TimeSpan.FromSeconds(30);

    /// <summary>How long a connection that could not be opened answers "not ready" without being opened again, so an outage does not cost every report a connection attempt.</summary>
    internal static readonly TimeSpan UnreachableRetry = TimeSpan.FromSeconds(5);

    /// <summary>What is known about the table, which outlives this store when the registration it wraps is scoped or transient.</summary>
    private readonly SavedViewReadiness state = new();

    /// <summary>A store whose knowledge of the table is <paramref name="state"/>, shared by every store the container makes.</summary>
    internal SavedViewStore(ISavedReportStore inner, ConnectionCatalog catalog, IReportConnectionFactory connections, ILogger<SavedViewStore> logger,
        IHttpContextAccessor? http, TimeProvider? time, SavedViewReadiness state) : this(inner, catalog, connections, logger, http, time)
        => this.state = state;

    IReportStoreSetup<SavedReportStoreConfig>? ISavedReportStore.Setup => inner.Setup;

    /// <summary>
    /// Whether saved views work now. The first look reads the database only. When the table is not there and nothing says
    /// the account cannot create it, it goes through the store, whose auto-create then makes it, as using a report always has.
    /// </summary>
    public async Task<bool> ReadyAsync(CancellationToken ct = default)
    {
        // A site that replaced the store answers for its own.
        if (inner.Setup is not { } store) return true;
        SavedReportStoreConfig config;
        try { config = store.Configuration; }
        catch (InvalidOperationException error) { Report(error, "saved-report storage is not configured properly."); return false; }
        var target = (config.ConnectionName, config.TableName);
        if (state.Usable.ContainsKey(target)) return true;
        var clock = time ?? TimeProvider.System;
        if (clock.GetUtcNow().UtcTicks < Volatile.Read(ref state.UnreachableUntil)) return false;
        // Requests asking at once share one look: it is not cancelled with any one of them, and each stops waiting when it is.
        Lazy<Task<bool>> look;
        Lazy<Task<bool>>? started = null;
        lock (state.Gate)
        {
            // A look that has finished answers nobody after it: the database may have changed since.
            if (state.Looking is { IsValueCreated: true, Value.IsCompleted: true }) state.Looking = null;
            look = state.Looking ??= started = new(() => LookAsync(store, config, target, clock));
        }
        if (started is not null)
            _ = started.Value.ContinueWith(_ => { lock (state.Gate) if (ReferenceEquals(state.Looking, started)) state.Looking = null; },
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return await look.Value.WaitAsync(ct);
    }

    private async Task<bool> LookAsync(IReportStoreSetup<SavedReportStoreConfig> store, SavedReportStoreConfig config, (string, string) target, TimeProvider clock)
    {
        DatabaseInspection? inspection = null;
        try { inspection = await InspectAsync(catalog, connections, config, [config.TableName], CancellationToken.None); }
        // A declared dialect over a connection type only the store knows how to drive: the store has to find out by using it.
        catch (Exception) { }
        if (inspection is { Reachable: false })
        {
            Volatile.Write(ref state.UnreachableUntil, (clock.GetUtcNow() + UnreachableRetry).UtcTicks);
            Report(null, $"the connection {config.ConnectionName} cannot be opened.");
            return false;
        }
        var table = inspection?.StateOf(config.TableName) ?? InspectedTableState.Missing;
        if (table == InspectedTableState.NoAccess) { Report(null, $"this account may not read and write {config.TableName} on connection {config.ConnectionName}."); return false; }
        if (table == InspectedTableState.Missing && inspection is not null && (!config.AutoCreate || inspection.CanCreateTables == false))
        {
            Report(null, $"the table {config.TableName} is missing on connection {config.ConnectionName}, and this account {(config.AutoCreate ? "may not create it" : "is not set to create it")}.");
            return false;
        }
        // Only the create waits: the look above runs every time, so a table made by hand is found at once.
        if (table == InspectedTableState.Missing && clock.GetUtcNow().UtcTicks < Volatile.Read(ref state.CreateWaitsUntil)) return false;
        try
        {
            if (table == InspectedTableState.Missing) await store.InitializeAsync(CancellationToken.None);
        }
        catch (Exception error)
        {
            Volatile.Write(ref state.CreateWaitsUntil, (clock.GetUtcNow() + CreateRetry).UtcTicks);
            Report(error, $"the table {config.TableName} could not be created on connection {config.ConnectionName}.");
            return false;
        }
        state.Usable[target] = true;
        return true;
    }

    /// <summary>What the feature's status and readiness both look through: the store's own connection, ensuring no schema when it opens.</summary>
    internal static async Task<DatabaseInspection> InspectAsync(ConnectionCatalog catalog, IReportConnectionFactory connections, SavedReportStoreConfig config, IReadOnlyList<string> tables, CancellationToken ct)
    {
        await using var connection = Inspectable(catalog, connections, config.ConnectionName);
        return await DatabaseInspector.InspectAsync(connection, tables, config.Dialect == ReportDialect.Oracle11g, ct);
    }

    /// <summary>A connection AppBlocks knows comes from its catalog; the engine's own data sources open as they are and ensure nothing.</summary>
    private static DbConnection Inspectable(ConnectionCatalog catalog, IReportConnectionFactory connections, string name)
    {
        try { return catalog.Inspectable(name); }
        catch (ArgumentException) { return connections.CreateConnection(name); }
    }

    private void Report(Exception? error, string reason)
    {
        if (Interlocked.Exchange(ref state.Reported, reason) == reason) return;
        var detail = error is null ? "" : " " + DbErrorClassifier.Classify(StoreDialect(), error).Summary;
        logger.LogWarning(error, "Saved report views are off: {Reason}{Detail} Grant the permission or run the script shown in Settings > AppBlocks > Database setup. Reports keep working, and saved views return without a restart once this is done.",
            reason, detail);
    }

    /// <summary>
    /// The database the store is configured for, which names an error its provider does not identify itself; SQL Server, as
    /// before, for a store AppBlocks did not configure or a configuration that cannot be read.
    /// </summary>
    private ReportDialect StoreDialect()
    {
        try { return inner.Setup?.Configuration.Dialect ?? ReportDialect.SqlServer; }
        catch (InvalidOperationException) { return ReportDialect.SqlServer; }
    }

    private async Task<T> ReadAsync<T>(Func<Task<T>> read, T nothing, CancellationToken ct)
    {
        if (!await ReadyAsync(ct)) return nothing;
        try
        {
            var result = await read();
            // Only a read that worked says they are back: a table can be there and still not be the one the store needs.
            if (Interlocked.Exchange(ref state.Reported, null) is not null) logger.LogInformation("Saved report views work again.");
            return result;
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            // It worked before and has stopped, so the next request looks again.
            state.Usable.Clear();
            Report(error, "the saved-report table stopped answering.");
            return nothing;
        }
    }

    /// <summary>Whether this request is someone with no account asking about a report block. Work outside a request, such as a synchronization at startup, is not.</summary>
    private bool HiddenFrom(string reportName) => http?.HttpContext is { } context && context.User.Identity?.IsAuthenticated != true
        && AppBlockContent.ParseBlockName(reportName, out _, out _);

    public async Task<SavedReport?> Get(long id, CancellationToken ct = default)
    {
        var report = await ReadAsync(() => inner.Get(id, ct), null, ct);
        return report is not null && HiddenFrom(report.ReportName) ? null : report;
    }
    public Task<SavedReport?> FindConfiguredFile(string reportName, string sourceFile, CancellationToken ct = default) => inner.FindConfiguredFile(reportName, sourceFile, ct);
    public Task<IReadOnlyList<SavedReport>> ListFamily(string reportName, CancellationToken ct = default)
        => HiddenFrom(reportName) ? Task.FromResult<IReadOnlyList<SavedReport>>([]) : ReadAsync(() => inner.ListFamily(reportName, ct), [], ct);
    public Task<SavedReport?> FindDefault(string reportName, CancellationToken ct = default)
        => HiddenFrom(reportName) ? Task.FromResult<SavedReport?>(null) : ReadAsync(() => inner.FindDefault(reportName, ct), null, ct);
    public Task<SavedReport?> FindTitleCollision(string reportName, string title, string? owner, bool isPublic, long? exceptId = null, CancellationToken ct = default)
        => ReadAsync(() => inner.FindTitleCollision(reportName, title, owner, isPublic, exceptId, ct), null, ct);
    public Task<IReadOnlyList<SavedReport>> ListAll(CancellationToken ct = default) => ReadAsync(() => inner.ListAll(ct), [], ct);
    public Task<IReadOnlyList<string>> ListOwners(CancellationToken ct = default) => ReadAsync(() => inner.ListOwners(ct), [], ct);
    public Task Create(SavedReport report, CancellationToken ct = default) => inner.Create(report, ct);
    public async Task<bool> Update(SavedReport report, SavedReport expected, CancellationToken ct = default)
        => await OwnerAudited(await inner.Update(report, expected, ct), report, expected);
    public async Task<bool> ReplaceDefault(SavedReport report, SavedReport expected, SavedReport currentDefault, CancellationToken ct = default)
        => await OwnerAudited(await inner.ReplaceDefault(report, expected, currentDefault, ct), report, expected);

    private async Task<bool> OwnerAudited(bool changed, SavedReport report, SavedReport expected)
    {
        if (changed) await ReportActivity.AuditOwnerAsync(http?.HttpContext, expected, report);
        return changed;
    }

    public Task<bool> Delete(SavedReport expected, CancellationToken ct = default) => inner.Delete(expected, ct);
    public Task<bool> Delete(long id, CancellationToken ct = default) => inner.Delete(id, ct);
}

/// <summary>
/// What a site's saved-view stores know about their table: one per container, so a store registered as scoped or transient
/// still looks once, logs once and waits between tries as a single store does.
/// </summary>
internal sealed class SavedViewReadiness
{
    public readonly ConcurrentDictionary<(string Connection, string Table), bool> Usable = new();
    public readonly object Gate = new();
    /// <summary>The look in progress, which requests asking at the same time share.</summary>
    public Lazy<Task<bool>>? Looking;
    public string? Reported;
    public long CreateWaitsUntil;
    public long UnreachableUntil;
}
