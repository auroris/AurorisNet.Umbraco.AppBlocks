using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.Extensions.Options;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.Databases;

namespace AurorisNet.AppBlocks.DataSources;

/// <summary>
/// What every data source shares: the application connections and dialects, the plan cache, the create
/// receipts and the clock. Plans are cached by definition fingerprint for a minute, so a published change takes
/// effect at once and a change to the database schema within about a minute, rebuilt in the background while the
/// expired plan serves. A failure is cached too and retried in the background while it serves, after five seconds,
/// then ten, doubling to a minute while the source stays unavailable.
/// </summary>
public sealed class DataSourceRuntime(IApplicationConnectionFactory connections, ILogger<DataSourceRuntime> logger,
    TimeProvider? time = null, ConnectionCatalog? managed = null, IOptions<DataSourceOptions>? options = null, IDataSourceReceiptStore? receipts = null,
    IHostApplicationLifetime? lifetime = null, IProcedureBridge? procedures = null)
{
    private static readonly TimeSpan PlanLifetime = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan ProblemLifetime = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaxProblemLifetime = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan ReminderInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan DefinitionLifetime = TimeSpan.FromMinutes(5);
    private const int PlanCapacity = 500;
    private const int DefinitionCapacity = 1000;
    private const int HealthCapacity = 500;
    // A definition is an immutable record, and the cached definitions are the same instances from one request to the next.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DataSourceDefinition, string> fingerprints = new();
    private readonly ConcurrentDictionary<string, PlanEntry> plans = new();
    private readonly ConcurrentDictionary<string, Lazy<PlanEntry>> building = new();
    private readonly ConcurrentDictionary<string, SourceHealth> unavailable = new();
    private readonly ConcurrentDictionary<(Type Kind, Guid Key, DateTime Updated, string Dependencies), (object? Definition, DateTimeOffset Expires)> definitions = new();
    private readonly ConcurrentDictionary<(Type Kind, Guid Key, DateTime Updated, string Dependencies), Lazy<object?>> reading = new();
    private readonly TimeProvider clock = time ?? TimeProvider.System;

    /// <summary>A source whose plan failed: since when, and when its outage was last logged.</summary>
    private sealed record SourceHealth(string Alias, DateTimeOffset Since, DateTimeOffset Logged);

    /// <summary>
    /// A published node's definition, read once per published version and per version of what it reads besides
    /// the node, given by <paramref name="dependencies"/>: a report's data source, for one. Kept five minutes, so
    /// a renamed member group reaches the definition without a republish; <paramref name="read"/> reports and
    /// logs its own problems. Callers that ask for the same version meanwhile wait for one read and share it.
    /// </summary>
    public T? Definition<T>(Guid key, DateTime updated, Func<T?> read, string dependencies = "") where T : class
    {
        var id = (typeof(T), key, updated, dependencies);
        if (definitions.TryGetValue(id, out var cached) && cached.Expires > clock.GetUtcNow()) return (T?)cached.Definition;
        var mine = new Lazy<object?>(() => ReadDefinition(id, read), LazyThreadSafetyMode.ExecutionAndPublication);
        var shared = reading.GetOrAdd(id, mine);
        // A read that throws is not kept: the next caller reads again.
        try { return (T?)shared.Value; }
        finally { if (ReferenceEquals(shared, mine)) reading.TryRemove(new KeyValuePair<(Type, Guid, DateTime, string), Lazy<object?>>(id, mine)); }
    }

    private object? ReadDefinition<T>((Type Kind, Guid Key, DateTime Updated, string Dependencies) id, Func<T?> read) where T : class
    {
        if (definitions.TryGetValue(id, out var cached) && cached.Expires > clock.GetUtcNow()) return cached.Definition;
        var definition = read();
        var now = clock.GetUtcNow();
        Trim(definitions, DefinitionCapacity, now, entry => entry.Expires);
        definitions[id] = (definition, now + DefinitionLifetime);
        return definition;
    }

    /// <summary>
    /// Keeps a cache near its capacity: when it is over, removes what has expired, and then, if it is still over, the entries that
    /// expire first, which are the oldest, down to nine tenths of the capacity.
    /// </summary>
    private static void Trim<TKey, TValue>(ConcurrentDictionary<TKey, TValue> cache, int capacity, DateTimeOffset now, Func<TValue, DateTimeOffset> expires)
        where TKey : notnull
    {
        if (cache.Count <= capacity) return;
        foreach (var stale in cache.Where(entry => expires(entry.Value) <= now).Select(entry => entry.Key).ToArray()) cache.TryRemove(stale, out _);
        var overflow = cache.Count - capacity + capacity / 10;
        if (cache.Count <= capacity || overflow <= 0) return;
        foreach (var oldest in cache.OrderBy(entry => expires(entry.Value)).Take(overflow).Select(entry => entry.Key).ToArray()) cache.TryRemove(oldest, out _);
    }

    /// <summary>Prepares a read projection for a companion query engine; null when the source's schema is unavailable.</summary>
    public DataSourceReadQuery? PrepareQuery(DataSourceDefinition definition, string? additionalPredicate = null)
        => Plan(definition).Plan is { InMemory: false, CanQuery: true } plan ? new(plan, () => Now(definition), additionalPredicate) : null;

    internal ILogger Logger => logger;
    internal DataSourceOptions Options { get; } = options?.Value ?? new();
    internal IDataSourceReceiptStore Receipts { get; } = receipts ?? new DataSourceReceipts(time, options);
    /// <summary>
    /// The current moment with the web server's offset. Its local wall time is what <c>:NOW</c> binds and the audit
    /// columns record; its UTC time is what <c>:NOW_UTC</c> binds. Both come from one reading, so they agree in the
    /// autumn hour that repeats.
    /// </summary>
    public DateTimeOffset Now() => clock.GetLocalNow();

    /// <summary>
    /// The current moment as a data source's date-times hold it: with the web server's offset, or at UTC for a source that keeps UTC, so
    /// that <c>:NOW</c> and the audit columns write UTC wall time there. <c>:NOW_UTC</c> is the same moment either way.
    /// </summary>
    public DateTimeOffset Now(DataSourceDefinition definition) => As(definition, clock.GetUtcNow());

    /// <summary>One clock reading as <paramref name="definition"/>'s date-times hold it, for a save that writes to several data sources.</summary>
    internal DateTimeOffset As(DataSourceDefinition definition, DateTimeOffset moment)
        => definition.DateTimes == DataSourceDateTimes.Utc ? moment.ToUniversalTime() : TimeZoneInfo.ConvertTime(moment, clock.LocalTimeZone);

    /// <summary>The cached plan for a definition or the reason its database schema could not be read.</summary>
    public sealed record PlanEntry(DataSourcePlan? Plan, string? Problem, DateTimeOffset Expires, long SchemaRevision)
    {
        // An Umbraco startup handler can ensure a schema after the host has already reported started.
        internal bool IsFresh(DateTimeOffset now) => Expires > now && (Plan is not null || SchemaRevision == ApplicationDatabase.SchemaRevision);

        /// <summary>How many builds in a row have failed, which lengthens the wait before the next one; 0 for a plan.</summary>
        internal int Failures { get; init; }
    }

    /// <summary>
    /// The plan for a definition. One build runs at a time for each definition and connection revision, and callers that ask meanwhile
    /// share it. An entry past its time keeps serving while one rebuild runs in the background, so no request waits for the schema to be
    /// read again: a working plan after its minute, and a problem after its retry interval. Only a definition with no entry yet, or with a
    /// problem found before the application database's schema last changed, is built while its callers wait.
    /// </summary>
    public PlanEntry Plan(DataSourceDefinition definition)
    {
        var key = PlanKey(definition);
        if (plans.TryGetValue(key, out var cached))
        {
            if (cached.IsFresh(clock.GetUtcNow())) return cached;
            // A schema installed since the problem was found is likely what the source lacked, so its callers wait to see it.
            if (cached.Plan is not null || cached.SchemaRevision == ApplicationDatabase.SchemaRevision)
            {
                var rebuild = Building(key, definition, out var started);
                if (started) _ = Task.Run(() => Finish(key, rebuild));
                return cached;
            }
        }
        var build = Building(key, definition, out var mine);
        try { return build.Value; }
        finally { if (mine) building.TryRemove(new KeyValuePair<string, Lazy<PlanEntry>>(key, build)); }
    }

    /// <summary>The plan cache's key for a definition: its fingerprint, computed once per definition instance, and its connection's revision.</summary>
    private string PlanKey(DataSourceDefinition definition)
        => fingerprints.GetValue(definition, static d => d.ComputeFingerprint()) + ":" + managed?.Revision(definition.Connection)
            + ":" + ProcedureRevision(definition);

    /// <summary>Includes missing and unavailable registrations so cached failures also change on registration.</summary>
    public string ProcedureRevision(DataSourceDefinition definition) => string.Join("|",
        new[] { definition.Source, definition.CustomStatements.Insert, definition.CustomStatements.Update, definition.CustomStatements.Delete }
            .Where(ProcedureCallSpec.IsProcedure).Select(text => {
                var spec = ProcedureCallSpec.Parse(text, text == definition.Source ? SqlUse.RowSource : SqlUse.Statement, []);
                return spec is null ? "invalid" : spec.Name + ":" + (procedures?.Describe(spec.Name)?.Revision ?? "missing")
                    + ":" + (procedures?.Describe(spec.Name)?.Available.ToString() ?? "false");
            }));

    internal bool IsCurrent(DataSourcePlan plan) => plan.ConnectionRevision == managed?.Revision(plan.Definition.Connection)
        && plan.ProcedureRevisions.All(pair => procedures?.Describe(pair.Key) is { Available: true } entry && entry.Revision == pair.Value);

    /// <summary>The build running for a key, or a new one that this caller <paramref name="started"/>.</summary>
    private Lazy<PlanEntry> Building(string key, DataSourceDefinition definition, out bool started)
    {
        var mine = new Lazy<PlanEntry>(() => Store(key, definition), LazyThreadSafetyMode.ExecutionAndPublication);
        var build = building.GetOrAdd(key, mine);
        started = ReferenceEquals(build, mine);
        return build;
    }

    private void Finish(string key, Lazy<PlanEntry> build)
    {
        try { _ = build.Value; }
        finally { building.TryRemove(new KeyValuePair<string, Lazy<PlanEntry>>(key, build)); }
    }

    /// <summary>Builds a plan and keeps it, or the problem that stopped it; an entry another build stored meanwhile is kept instead.</summary>
    private PlanEntry Store(string key, DataSourceDefinition definition)
    {
        var now = clock.GetUtcNow();
        plans.TryGetValue(key, out var previous);
        if (previous is not null && previous.IsFresh(now)) return previous;
        var schemaRevision = ApplicationDatabase.SchemaRevision;
        var errors = new List<string>();
        var plan = Build(definition, errors, compileStatements: false, out var failure);
        now = clock.GetUtcNow();
        PlanEntry entry;
        if (plan is not null)
        {
            entry = new PlanEntry(plan, null, now + PlanLifetime, schemaRevision);
            Recovered(key);
        }
        else
        {
            // Failures in a row lengthen the wait; a schema change since the last one starts the count again.
            var failures = previous is { Plan: null } && previous.SchemaRevision == schemaRevision ? previous.Failures + 1 : 1;
            entry = new PlanEntry(null, errors.Count > 0 ? string.Join(" ", errors) : "The data source could not be prepared.", now + RetryAfter(failures), schemaRevision)
                { Failures = failures };
            // A form can ask for its fields before the site's startup handler has installed the underlying table.
            // Retry that lookup immediately after installation instead of caching, or reporting, the pre-install failure.
            if (lifetime?.ApplicationStarted.IsCancellationRequested == false) return entry;
            Unavailable(key, definition, entry.Problem!, failure, now);
        }
        Trim(plans, PlanCapacity, now, cached => cached.Expires);
        return plans[key] = entry;
    }

    /// <summary>Five seconds after the first failure, doubling with each failure in a row up to a minute.</summary>
    internal static TimeSpan RetryAfter(int failures)
    {
        var interval = ProblemLifetime * Math.Pow(2, Math.Clamp(failures - 1, 0, 10));
        return interval < MaxProblemLifetime ? interval : MaxProblemLifetime;
    }

    /// <summary>
    /// Logs a source that has become unavailable, with the exception that stopped it, and afterwards a reminder every few minutes
    /// while it stays unavailable, rather than a warning on every retry.
    /// </summary>
    private void Unavailable(string key, DataSourceDefinition definition, string problem, Exception? failure, DateTimeOffset now)
    {
        if (!unavailable.TryGetValue(key, out var known))
        {
            Trim(unavailable, HealthCapacity, DateTimeOffset.MinValue, health => health.Logged);
            if (unavailable.TryAdd(key, new(definition.Alias, now, now)))
                logger.LogWarning(failure, "Data source {Alias} is not available: {Problem}", definition.Alias, problem);
            return;
        }
        if (now - known.Logged < ReminderInterval) return;
        if (unavailable.TryUpdate(key, known with { Logged = now }, known))
            logger.LogWarning("Data source {Alias} is still not available, since {Since:u}: {Problem}", definition.Alias, known.Since, problem);
    }

    /// <summary>Logs a source that was unavailable and has built its plan again.</summary>
    private void Recovered(string key)
    {
        if (unavailable.TryRemove(key, out var known))
            logger.LogInformation("Data source {Alias} is available again; it was unavailable since {Since:u}.", known.Alias, known.Since);
    }

    /// <summary>
    /// Everything publishing checks against the database: the connection, the row source, the restriction, the key
    /// columns, every column and bind variable the definition names, and that custom statements compile.
    /// </summary>
    public IReadOnlyList<string> Validate(DataSourceDefinition definition) => Validate(definition, new List<string>());

    /// <summary>The checks of <see cref="Validate(DataSourceDefinition)"/>, with what publishing reports without refusing in <paramref name="warnings"/>.</summary>
    public IReadOnlyList<string> Validate(DataSourceDefinition definition, ICollection<string> warnings)
    {
        var errors = new List<string>();
        if (Logged(definition, Build(definition, errors, compileStatements: true, out var failure, warnings), failure) is null && errors.Count == 0)
            errors.Add("The data source could not be prepared.");
        return errors;
    }

    /// <summary>Authoring tests inspect the current schema, without reusing a cached application plan.</summary>
    public DataSourcePlan? Inspect(DataSourceDefinition definition, List<string> errors, ICollection<string>? warnings = null, SqlPreviewTrace? trace = null)
        => Logged(definition, Build(definition, errors, compileStatements: true, out var failure, warnings, trace), failure);

    /// <summary>Publishing and authoring checks log every schema read that throws, as they are asked for by a person, not on every request.</summary>
    private DataSourcePlan? Logged(DataSourceDefinition definition, DataSourcePlan? plan, Exception? failure)
    {
        if (failure is not null)
            logger.LogWarning(failure, "Data source {Alias} could not read its schema through {Connection}.", definition.Alias, definition.Connection);
        return plan;
    }

    /// <param name="failure">What a provider or catalog threw, for the caller to log; the plan cache logs only changes of state.</param>
    private DataSourcePlan? Build(DataSourceDefinition definition, List<string> errors, bool compileStatements, out Exception? failure,
        ICollection<string>? warnings = null, SqlPreviewTrace? trace = null)
    {
        failure = null;
        var start = errors.Count;
        definition.ValidateAccess(errors);
        if (errors.Count != start) return null;
        if (Dialect(definition.Connection, errors) is not { } dialect) return null;
        var connectionRevision = managed?.Revision(definition.Connection);
        try
        {
            using var connection = connections.CreateConnection(definition.Connection);
            connection.Open();
            if (dialect.Kind == DatabaseDialect.Oracle && int.TryParse(connection.ServerVersion.Split('.')[0], out var major) && major < 12)
            {
                dialect = OracleDialect.Legacy;
                connections.SetDetectedDialect(definition.Connection, DatabaseDialect.Oracle11g);
            }
            var plan = DataSourcePlanner.Build(definition, dialect, connection, errors, compileStatements, warnings, Options.CommandTimeoutSeconds, trace, procedures);
            if (plan is not null) plan.ConnectionRevision = connectionRevision;
            return plan;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // Whatever a provider or catalog throws becomes the data source's problem, reported and retried,
            // rather than a failure of every page and catalogue request that touches it.
            failure = error;
            errors.Add($"The schema could not be read through connection {definition.Connection}: {error.Message}");
            return null;
        }
    }

    /// <summary>The dialect resolved for a registered application connection.</summary>
    public SqlDialect? Dialect(string connection, ICollection<string> errors)
    {
        DatabaseDialect? dialect;
        try { dialect = connections.Dialect(connection); }
        catch (ConnectionNotRegisteredException)
        {
            errors.Add($"The connection {connection} is not registered. Choose a managed connection or register it with AddAppBlocks.");
            return null;
        }
        catch (InvalidOperationException error)
        {
            // A driver the site has not installed, or a provider AppBlocks does not know: the reason is the message.
            errors.Add($"Connection {connection} cannot be used: {error.Message}");
            return null;
        }
        if (dialect is { } known && SqlDialect.For(known) is { } result) return result;
        errors.Add($"Connection {connection} uses {dialect?.ToString() ?? "an unknown database"}; supported data sources are SQLite, SQL Server, PostgreSQL and Oracle.");
        return null;
    }

    public async Task<DbConnection> OpenAsync(string name, CancellationToken ct)
    {
        var connection = connections.CreateConnection(name);
        // The engine sorts SQLite text by this collation, so a connection from a site's own factory needs it too.
        AurorisNet.AppBlocks.Databases.SqliteText.Register(connection);
        try { await connection.OpenAsync(ct); return connection; }
        catch { await connection.DisposeAsync(); throw; }
    }
}

/// <summary>
/// The default <see cref="IDataSourceReceiptStore"/>: receipts in this process's memory for <see cref="DataSourceOptions.ReceiptLifetimeMinutes"/>,
/// and creates with the same key waiting for each other on one of 64 gates. Memory is enough on one web server: the browser makes a new key
/// after every successful save, so a receipt only has to outlast a retry, and an application database needs no receipts table of its own.
/// </summary>
internal sealed class DataSourceReceipts(TimeProvider? time = null, IOptions<DataSourceOptions>? options = null) : IDataSourceReceiptStore
{
    private readonly TimeProvider clock = time ?? TimeProvider.System;
    private readonly DataSourceOptions settings = options?.Value ?? new();
    private readonly ConcurrentDictionary<string, (DataSourceReceipt Receipt, DateTimeOffset Expires)> receipts = new();
    private readonly SemaphoreSlim[] gates = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    /// <summary>
    /// Enters the gate of each submission once and in one order, as a master/detail save needs, so two saves that share a gate wait for
    /// each other rather than for themselves.
    /// </summary>
    public async Task<IAsyncDisposable> EnterAsync(IReadOnlyCollection<string> submissions, CancellationToken ct)
    {
        var entered = new List<SemaphoreSlim>();
        try
        {
            foreach (var index in submissions.Select(Gate).Distinct().Order())
            {
                await gates[index].WaitAsync(ct);
                entered.Add(gates[index]);
            }
            return new Releases(entered);
        }
        catch { await new Releases(entered).DisposeAsync(); throw; }
    }

    private int Gate(string submission) => (submission.GetHashCode(StringComparison.Ordinal) & int.MaxValue) % gates.Length;

    public ValueTask<DataSourceReceipt?> FindAsync(string submission, CancellationToken ct)
        => new(receipts.TryGetValue(submission, out var entry) && entry.Expires > clock.GetUtcNow() ? entry.Receipt : null);

    public ValueTask AddAsync(string submission, DataSourceReceipt receipt, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var capacity = Math.Max(1, settings.ReceiptCapacity);
        if (receipts.Count >= capacity)
        {
            foreach (var stale in receipts.Where(r => r.Value.Expires <= now).Select(r => r.Key).ToArray())
                receipts.TryRemove(stale, out _);
            if (receipts.Count >= capacity)
            {
                var overflow = receipts.Count - capacity + Math.Max(1, capacity / 10);
                foreach (var oldest in receipts.OrderBy(r => r.Value.Expires).Take(overflow).Select(r => r.Key).ToArray())
                    receipts.TryRemove(oldest, out _);
            }
        }
        receipts[submission] = (receipt, now + TimeSpan.FromMinutes(settings.ReceiptLifetimeMinutes));
        return ValueTask.CompletedTask;
    }

    private sealed class Releases(IReadOnlyList<SemaphoreSlim> entered) : IAsyncDisposable
    {
        private int released;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref released, 1) == 0) foreach (var gate in entered.Reverse()) gate.Release();
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>Registers execution services and validates the data-source engine settings.</summary>
public static class DataSourceRuntimeExtensions
{
    public static IUmbracoBuilder AddDataSourceRuntime(this IUmbracoBuilder builder)
    {
        builder.Services.AddOptions<DataSourceOptions>().Bind(builder.Config.GetSection(DataSourceOptions.Section))
            .Validate(options => options.CommandTimeoutSeconds >= 0, "AppBlocks:DataSources:CommandTimeoutSeconds must be at least 0.")
            .Validate(options => options.MaxChanges >= 1, "AppBlocks:DataSources:MaxChanges must be at least 1.")
            .Validate(options => options.ReceiptLifetimeMinutes >= 1, "AppBlocks:DataSources:ReceiptLifetimeMinutes must be at least 1.")
            .Validate(options => options.ReceiptCapacity >= 1, "AppBlocks:DataSources:ReceiptCapacity must be at least 1.")
            .ValidateOnStart();
        // A load-balanced site registers a store its servers share; one registered before or after this one replaces it.
        builder.Services.TryAddSingleton<IDataSourceReceiptStore, DataSourceReceipts>();
        builder.Services.AddSingleton<DataSourceRuntime>();
        builder.Services.TryAddScoped<IDataSourceUserResolver, UmbracoDataSourceUsers>();
        builder.Services.TryAddScoped<BindVariableProviders>();
        builder.Services.TryAddScoped<DataSourceHandlers>();
        builder.Services.AddHostedService<DataSourceHandlerValidation>();
        return builder;
    }
}
