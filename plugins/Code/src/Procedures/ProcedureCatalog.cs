using System.Text.Json;
using AurorisNet.AppBlocks.Api;
using AurorisNet.AppBlocks.Code;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.Databases;
using AurorisNet.AppBlocks.DataSources;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Notifications;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.Procedures;

internal sealed record ProcedureEntry(ProcedureDefinition Definition, string State, string Revision, string? Error = null)
{
    internal bool Available => State is "Ready" or "Drifted";
    internal bool HttpOnly { get; init; }
    internal DatabaseProcedureObservation? Observation { get; init; }
    // Only the management editor needs a preview of a conflicting unmanaged object.
    public object? ObservedTarget => State == "NotDeployed" && Observation?.Routine is { } live
        ? new { live.Name, live.Location, live.Connection, live.Schema, live.ObjectName, live.ObjectKind, live.IdentityArguments, live.CatalogSha256, live.Parameters }
        : null;
}

internal sealed record ProcedureSnapshot(ProcedureFile File, int Generation, string Connections, IReadOnlyList<ProcedureEntry> Entries)
{
    internal string Fingerprint { get; init; } = "";
    internal long? PendingSourceCheck { get; init; }
    internal ProcedureEntry? Find(string name) => Entries.FirstOrDefault(p => p.Definition.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Plans see stable plain metadata, never a scoped service or a type from a collectible assembly.</summary>
internal sealed class ProcedureCatalog(ProcedureStore store, ProcedureValidator validator, CodeCompilation compilation,
    DatabaseProcedureExecutor database, ConnectionCatalog connections, IServiceScopeFactory scopes, ILogger<ProcedureCatalog> logger) : IProcedureBridge
{
    private readonly SemaphoreSlim reads = new(1, 1);
    private readonly Dictionary<string, string> externalEdits = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, ProcedureDefinition> workingCSharp = new(StringComparer.OrdinalIgnoreCase);
    private string? workingFingerprint;
    private volatile ProcedureSnapshot? current;
    internal void Invalidate() => current = null;

    internal async Task<ProcedureSnapshot> LoadAsync(CancellationToken ct, bool refresh = false)
    {
        await compilation.WaitForStartupAsync(ct);
        var (file, generation, sourceCheck, revisions, targets) = ReadInputs();
        bool Fresh(ProcedureSnapshot snapshot) => !refresh && snapshot.File.Revision == file.Revision
            && snapshot.Generation == generation.Number && snapshot.Fingerprint == generation.Fingerprint && snapshot.Connections == targets
            && (snapshot.PendingSourceCheck == null || snapshot.PendingSourceCheck == sourceCheck)
            && snapshot.File.Problems.SequenceEqual(file.Problems)
            && !snapshot.Entries.Any(e => (e.Available || e.State == "Missing") && e.Definition.CodePath is { } path
                && File.Exists(Path.Combine(compilation.Folder.Root, path)) != e.Available);
        if (current is { } cached && Fresh(cached)) return cached;
        await reads.WaitAsync(ct);
        try
        {
            (file, generation, sourceCheck, revisions, targets) = ReadInputs();
            if (current is { } other && Fresh(other)) return other;

            var nextWorking = new Dictionary<string, ProcedureDefinition>(StringComparer.OrdinalIgnoreCase);
            bool? currentSources = null;
            bool waitingForSources = false;
            var entries = new List<ProcedureEntry>();
            foreach (var p in file.Entries)
            {
                var entry = p;
                string state = "Ready";
                DatabaseProcedureObservation? observation = null;
                bool httpOnly = false;
                string? error = null;
                try
                {
                    var normalized = validator.Validate(p, signature: false);
                    if (p.Location == ProcedureLocation.CSharp)
                    {
                        if (!compilation.CanCompile) throw new InvalidOperationException(compilation.Availability.Reason);
                        entry = normalized;
                        if (!File.Exists(compilation.Folder.Resolve(entry.CodePath!, true))) state = "Missing";
                        else
                        {
                            var previous = workingFingerprint == generation.Fingerprint ? workingCSharp.GetValueOrDefault(p.Name) : null;
                            if (previous != null) nextWorking[p.Name] = previous;
                            if (previous is null || !SameRegistration(entry, previous))
                            {
                                waitingForSources = true;
                                currentSources ??= await compilation.HasCurrentSourcesAsync(generation, ct);
                                if (currentSources == false)
                                    throw new InvalidOperationException("The C# registration requires a successful build of the current source files.");
                            }
                            entry = validator.Validate(CSharpProcedureExecutor.Describe(entry, generation, out httpOnly));
                            if (store.Gate.CurrentCount > 0) await ObserveSourceAsync(p, entry);
                            nextWorking[p.Name] = entry;
                        }
                    }
                    else if (revisions[p.Connection ?? ConnectionCatalog.ApplicationConnection] == null)
                        throw new InvalidOperationException("The procedure connection cannot be read.");
                    else if (p.ObjectName != null && !p.Name.Equals(p.ObjectName, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("The database object name differs from the registration.");
                    else
                    {
                        // An unsuccessful first deployment doesn't own the routine. Its preview must
                        // still change if another author creates, alters or removes that object.
                        if (p.DeployedSource == null || p.ObjectName == null) state = "NotDeployed";
                        observation = await database.ObserveAsync(p, ct);
                        if (observation.IsInvalid) throw new InvalidOperationException("The database routine is invalid.");
                        if (state != "NotDeployed" && observation.Routine is { } live)
                        {
                            if (p.CatalogSha256 != live.CatalogSha256 && !Signature(p).SequenceEqual(Signature(live)))
                                throw new InvalidOperationException("The database signature changed. Import or overwrite the routine.");
                            entry = validator.Validate(live with { DeployedSource = p.DeployedSource });
                            if (p.CatalogSha256 != live.CatalogSha256 || ProcedureStore.Hash(p.DeployedSource!) != p.SourceSha256) state = "Drifted";
                        }
                        else if (state != "NotDeployed") state = "Missing";
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if (state != "NotDeployed") state = "Invalid";
                    error = ex is InvalidOperationException or ArgumentException ? ex.Message : "The implementation could not be inspected.";
                    logger.LogWarning("Procedure {Name} is unavailable ({Reason}).", p.Name, ex.GetType().Name);
                }
                var revision = ProcedureStore.Hash(JsonSerializer.Serialize(entry, ProcedureStore.Json) + state + observation?.Revision + generation.Fingerprint + targets);
                entries.Add(new(entry, state, revision, error) { Observation = observation, HttpOnly = httpOnly });
            }
            workingCSharp = nextWorking;
            workingFingerprint = generation.Fingerprint;
            return current = new(file, generation.Number, targets, entries)
            {
                Fingerprint = generation.Fingerprint,
                PendingSourceCheck = waitingForSources && currentSources != true ? sourceCheck : null,
            };
        }
        finally { reads.Release(); }
    }

    private (ProcedureFile File, CodeGeneration Generation, long SourceCheck, Dictionary<string, string?> Revisions, string Targets) ReadInputs()
    {
        var file = store.Read();
        // LoadAsync has already waited for startup. If startup begins concurrently, reading the
        // generation here must not block class registration while the catalog lock is held.
        var generation = compilation.CurrentGeneration;
        var sourceCheck = compilation.SourceCheck;
        var revisions = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in file.Entries.Where(p => p.Location == ProcedureLocation.Database)
            .Select(p => p.Connection ?? ConnectionCatalog.ApplicationConnection).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try { revisions[name] = connections.Revision(name); }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                // A broken saved connection must not take down unrelated C# and published GET routes.
                revisions[name] = null;
                logger.LogWarning("Procedure connection {Connection} is unavailable ({Reason}).", name, error.GetType().Name);
            }
        }
        return (file, generation, sourceCheck, revisions, string.Join(";", revisions.Select(r => r.Key + "=" + r.Value)));
    }

    // Removing the HTTP route is safe during a failed build if the data-source caller rule is retained.
    private static bool SameRegistration(ProcedureDefinition entry, ProcedureDefinition previous)
        => Registration(entry) == Registration(entry.Route == null ? previous with { Method = null, Route = null } : previous);

    private static string Registration(ProcedureDefinition entry)
        => JsonSerializer.Serialize(entry with
        {
            Parameters = [], Columns = [], SourceSha256 = null,
            CreatedAt = default, CreatedBy = default, UpdatedAt = default, UpdatedBy = default,
        }, ProcedureStore.Json);

    private async Task ObserveSourceAsync(ProcedureDefinition registered, ProcedureDefinition observed)
    {
        if (registered.SourceSha256 == null || registered.SourceSha256 == observed.SourceSha256)
        {
            externalEdits.Remove(registered.Name);
            return;
        }
        if (observed.SourceSha256 is not { } hash || externalEdits.GetValueOrDefault(registered.Name) == hash) return;
        await using var scope = scopes.CreateAsyncScope();
        var audit = scope.ServiceProvider.GetRequiredService<IAuditService>();
        await audit.AddAsync(Umbraco.Cms.Core.Models.AuditType.Save, Guid.Empty, -1, "AppBlocks procedure",
            $"External C# edit to {registered.Name} detected after successful compilation.");
        externalEdits[registered.Name] = hash;
    }

    private static IEnumerable<string> Signature(ProcedureDefinition entry)
        => entry.Parameters.Select(p => $"{p.Name}:{p.Kind}:{p.Direction}:{p.HasDefault}:{p.StoreType}");

    // Core's planner is synchronous, as are its schema probes. The startup check primes this snapshot.
    private ProcedureEntry? Get(string name) => LoadAsync(CancellationToken.None).GetAwaiter().GetResult().Find(name);

    public ProcedureDescription? Describe(string name)
    {
        if (Get(name) is not { } found) return null;
        var p = found.Definition;
        return new(p.Name, found.Revision, p.Location == ProcedureLocation.Database ? p.Connection ?? ConnectionCatalog.ApplicationConnection : null,
            found.Available, p.ObjectKind == "FUNCTION", p.Parameters.Select(a => new ProcedureParameterInfo(a.Name, a.Kind,
                a.Direction != ProcedureDirection.Out, a.Direction != ProcedureDirection.In, a.Required, a.HasDefault,
                a.Source == ParameterSource.Context, ProcedureValidator.Body(a.Name))).ToArray(),
            p.Columns.Select(c => new DataSources.ProcedureColumn(c.Name, c.Kind)).ToArray(), found.Error) { HttpOnly = found.HttpOnly };
    }

    public string RenderFunction(string name, IReadOnlyList<ProcedureBoundArgument> arguments)
    {
        if (Get(name) is not { Available: true, Definition.ObjectKind: "FUNCTION" } found)
            throw new ProcedureUnavailableException("The function is unavailable.");
        var markers = arguments.ToDictionary(a => a.Name, a => a.Parameter, StringComparer.OrdinalIgnoreCase);
        return "(" + database.FunctionSql(found.Definition, markers) + ")";
    }
}

internal sealed class ProcedureRoutes(ProcedureCatalog catalog, ProcedureValidator validator, IServiceProvider services) : IApiRouteSource
{
    public async ValueTask<IReadOnlyList<ApiRoute>> RoutesAsync(CancellationToken ct)
    {
        var snapshot = await catalog.LoadAsync(ct);
        var routes = new List<ApiRoute>();
        foreach (var entry in snapshot.Entries)
        {
            var p = entry.Definition;
            if (p.Method is null || validator.Template(p, new List<string>()) is not { } route) continue;
            routes.Add(new(p.Method == ProcedureMethod.Post ? "POST" : "GET", route, "procedure", p.Name,
                call => services.GetRequiredService<ProcedureRunner>().RunAsync(call, entry)));
        }
        return routes;
    }
}

internal sealed class ProcedureStartup(ProcedureCatalog catalog, IRuntimeState runtime, ILogger<ProcedureStartup> logger)
    : INotificationAsyncHandler<UmbracoApplicationStartedNotification>
{
    public async Task HandleAsync(UmbracoApplicationStartedNotification notification, CancellationToken ct)
    {
        if (notification.IsRestarting || runtime.Level != RuntimeLevel.Run) return;
        var snapshot = await catalog.LoadAsync(ct, refresh: true);
        foreach (var problem in snapshot.File.Problems) logger.LogWarning("{Problem}", problem);
        foreach (var entry in snapshot.Entries.Where(e => e.State != "Ready"))
            logger.LogWarning("Procedure {Name} is {State}. {Reason}", entry.Definition.Name, entry.State, entry.Error);
    }
}

internal sealed class ProcedureHealthContributor(ProcedureCatalog catalog, ProcedureUsageService usages,
    ApiEndpointCatalog endpoints, ProcedureValidator validator) : IAppBlocksHealthContributor
{
    public string Label => "Procedures";
    public async Task<IEnumerable<string>> ProblemsAsync(CancellationToken ct)
    {
        var snapshot = await catalog.LoadAsync(ct, refresh: true);
        var conflicts = new List<string>();
        var routes = new List<(ProcedureMethod? Method, ApiRouteTemplate Route)>();
        foreach (var entry in snapshot.Entries)
        {
            var p = entry.Definition;
            if (validator.Template(p, new List<string>()) is not { } route) continue;
            if (p.Method == ProcedureMethod.Get) await endpoints.LoadAsync();
            if (routes.Any(r => p.Method == r.Method && r.Route.Overlaps(route))
                || p.Method == ProcedureMethod.Get && endpoints.Endpoints.Any(e => e.Route.Overlaps(route)))
                conflicts.Add($"{p.Name} conflicts with another {p.Method} route at {route.Text}.");
            routes.Add((p.Method, route));
        }
        return snapshot.File.Problems.Concat(snapshot.Entries.Where(p => p.State != "Ready" || p.Definition.PendingSource != null)
            .Select(p => $"{p.Definition.Name}: {p.State}. {p.Error ?? (p.Definition.PendingSource != null ? "A deployment failed." : "")}"))
            .Concat(conflicts).Concat(await usages.ProblemsAsync(ct)).ToArray();
    }
}
