using System.Text.Json;
using AurorisNet.AppBlocks.Api;
using AurorisNet.AppBlocks.Code;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.Databases;
using Umbraco.Cms.Core.Services;
using AuditType = Umbraco.Cms.Core.Models.AuditType;
using Umbraco.Cms.Core.Security;

namespace AurorisNet.AppBlocks.Procedures;

internal sealed record ProcedureChange(string? Revision, string? Name, ProcedureDefinition? Definition, string? Code,
    string? NewName, bool UpdateReferences, string? Confirmation, bool RemoveOnly, string? ExpectedSourceSha256,
    JsonElement Arguments, string? TestAs, string[]? Groups, Dictionary<string, string>? Targets, ProcedureUsage[]? Usages,
    string? ReplacementToken = null);

internal sealed class ProcedureEditor(ProcedureCatalog catalog, ProcedureStore store, ProcedureValidator validator,
    CodeCompilation compilation, DatabaseProcedureExecutor database, ApiEndpointCatalog endpoints, ConnectionCatalog connections,
    IMemberGroupService groups, IBackOfficeSecurityAccessor security, IAuditService audit, ProcedureUsageService usages,
    IConfiguration config)
{
    private Guid Actor => security.BackOfficeSecurity?.CurrentUser?.Key ?? Guid.Empty;
    private static string CodePath(string name) => CodeFolder.Normalize($"Procedures/{name}.cs", true);

    internal async Task<object> SnapshotAsync(CancellationToken ct, IReadOnlyList<string>? outcomes = null)
    {
        var snapshot = await catalog.LoadAsync(ct, refresh: true);
        return new
        {
            snapshot.File.Revision, snapshot.File.Problems, snapshot.Entries, outcomes,
            connections = connections.List(), groups = (await groups.GetAllAsync()).Select(g => g.Name),
            compilation.CanCompile, compilation.ReadOnly, compilation.Availability.Reason, basePath = ApiEndpointRoutes.BasePath(config),
        };
    }

    internal async Task<object> SourceAsync(string name, CancellationToken ct)
    {
        var file = store.Read();
        var entry = file.Find(name) ?? throw new FileNotFoundException("Unknown procedure.");
        var code = entry.PendingSource ?? entry.DeployedSource ?? "";
        if (entry.Location == ProcedureLocation.CSharp && File.Exists(compilation.Folder.Resolve(entry.CodePath!, true)))
            code = await compilation.Folder.ReadAsync(entry.CodePath!, ct);
        return new { code, file.Revision, sourceSha256 = ProcedureStore.Hash(code) };
    }

    internal async Task<IReadOnlyList<ProcedureDefinition>> ImportableAsync(string connection, CancellationToken ct)
    {
        var file = store.Read();
        return (await database.ListAsync(connection, ct)).Where(p => file.Find(p.Name) == null).ToArray();
    }

    private async Task VerifyAsync(ProcedureDefinition p, ProcedureFile file)
    {
        validator.Validate(p, signature: false);
        if (p.Callers == ProcedureCallers.MemberGroups)
        {
            var available = (await groups.GetAllAsync()).Select(g => g.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!p.MemberGroups.All(available.Contains)) throw new ArgumentException("Choose current Umbraco Member groups.");
        }
        if (validator.Template(p, new List<string>()) is not { } route) return;
        if (file.Entries.Any(e => !p.Name.Equals(e.Name, StringComparison.OrdinalIgnoreCase) && e.Method == p.Method
            && validator.Template(e, new List<string>())?.Overlaps(route) == true))
            throw new ArgumentException("Another procedure already answers this route and method.");
        if (p.Method != ProcedureMethod.Get) return;
        await endpoints.LoadAsync();
        if (endpoints.Endpoints.Any(e => e.Route.Overlaps(route))) throw new ArgumentException("A published API endpoint already answers this route.");
    }

    internal async Task AuditAsync(string operation, string? name, bool success, ProcedureDefinition? target = null)
    {
        var entry = (name == null ? null : store.Read().Find(name)) ?? target;
        var message = $"{operation} {name} {entry?.Location} {entry?.Connection} ({(success ? "completed" : "failed")})";
        await audit.AddAsync(operation == "delete" ? AuditType.Delete : AuditType.Save, Actor, -1, "AppBlocks procedure",
            message[..Math.Min(message.Length, 255)]);
    }

    private static IEnumerable<ProcedureDefinition> Replace(ProcedureFile file, ProcedureDefinition p)
        => file.Entries.Where(e => !p.Name.Equals(e.Name, StringComparison.OrdinalIgnoreCase)).Append(p);

    private ProcedureDefinition Stamp(ProcedureDefinition p, ProcedureDefinition? old) => p with
    {
        CreatedBy = old?.CreatedBy ?? Actor, CreatedAt = old?.CreatedAt ?? DateTimeOffset.UtcNow,
        UpdatedBy = Actor, UpdatedAt = DateTimeOffset.UtcNow,
        SourceSha256 = p.DeployedSource is null ? p.SourceSha256 : ProcedureStore.Hash(p.DeployedSource),
    };

    internal async Task<object> ChangeAsync(string operation, ProcedureChange request, CancellationToken ct)
    {
        if (compilation.ReadOnly) throw new ProcedureConflictException("The editor is read-only.");
        var name = request.Name ?? request.Definition?.Name;
        await store.Gate.WaitAsync(ct);
        var success = false;
        ProcedureDefinition? previous = null;
        try
        {
            var file = store.Check(request.Revision);
            previous = name == null ? null : file.Find(name);
            var outcomes = new List<string>();
            DatabaseProcedureObservation CheckTarget(ProcedureEntry? entry)
            {
                if (entry?.Observation == null || request.Targets?.GetValueOrDefault(entry.Definition.Name) != entry.Revision)
                    throw new ProcedureConflictException("The target changed since preview. Refresh before deploying.");
                return entry.Observation;
            }
            DatabaseProcedureObservation? expectedTarget = null;
            if (operation is "overwrite" or "import" && previous != null)
                expectedTarget = CheckTarget((await catalog.LoadAsync(ct, true)).Find(previous.Name));
            if (previous is { Location: ProcedureLocation.CSharp } && request.ExpectedSourceSha256 != null
                && File.Exists(compilation.Folder.Resolve(previous.CodePath!, true))
                && ProcedureStore.Hash(await compilation.Folder.ReadAsync(previous.CodePath!, ct)) != request.ExpectedSourceSha256)
                throw new ProcedureConflictException("The C# file changed. Reload it before editing.");
            switch (operation)
            {
                case "rebuild":
                    await usages.RebuildAsync(ct);
                    break;
                case "deploy-all":
                    var snapshot = await catalog.LoadAsync(ct, true);
                    var candidates = snapshot.Entries.Where(e => e.Definition.Location == ProcedureLocation.Database
                        && e.State is "Drifted" or "Missing" && e.Definition.PendingSource == null).ToList();
                    foreach (var entry in candidates) CheckTarget(entry);
                    foreach (var entry in candidates)
                    {
                        var p = file.Find(entry.Definition.Name)!;
                        try
                        {
                            file = await SaveAsync(file, p, p, p.DeployedSource!, ct, overwriteTarget: entry.Observation);
                            outcomes.Add(p.Name + " deployed.");
                            await AuditAsync("deploy", p.Name, true);
                        }
                        catch (Exception error) when (error is not OperationCanceledException)
                        {
                            outcomes.Add(p.Name + ": " + (error is PostgresReplacementRequiredException
                                ? "Open this procedure and confirm the PostgreSQL replacement individually."
                                : DatabaseProviderError.Describe(error)));
                            await AuditAsync("deploy", p.Name, false);
                            file = store.Read();
                        }
                    }
                    break;
                case "delete" when previous != null:
                    if (usages.Referenced(previous.Name, ct) && request.Confirmation != previous.Name)
                        throw new ProcedureConflictException("Type the procedure name to delete it while in use.");
                    if (!request.RemoveOnly) await DropAsync(previous, ct);
                    else if ((await catalog.LoadAsync(ct, true)).Find(previous.Name)?.State is not ("Missing" or "NotDeployed"))
                        throw new ProcedureConflictException("Remove entry applies only to a missing implementation.");
                    await store.SaveAsync(file, file.Entries.Where(e => e != previous), CancellationToken.None);
                    break;
                case "rename" when previous != null:
                    await RenameAsync(file, previous, request, ct);
                    break;
                case "import":
                    var target = expectedTarget?.Routine ?? request.Definition ?? throw new ArgumentException("Select a routine to import.");
                    if (previous != null && expectedTarget?.Routine == null)
                        throw new ProcedureConflictException("The current database definition cannot be imported.");
                    if (target.Location != ProcedureLocation.Database || !string.Equals(target.ObjectName, target.Name, StringComparison.OrdinalIgnoreCase))
                        throw new ArgumentException("Choose a database routine with a matching name.");
                    var imported = expectedTarget?.Routine ?? await database.InspectAsync(target, ct) ?? throw new ArgumentException("The routine was not found.");
                    if (previous == null && (target.CatalogSha256 == null || imported.CatalogSha256 != target.CatalogSha256))
                        throw new ProcedureConflictException("The selected routine changed. List the available routines again.");
                    imported = validator.Validate(imported with
                    {
                        Method = previous?.Method, Route = previous?.Route, Callers = previous?.Callers,
                        MemberGroups = previous?.MemberGroups ?? [], Response = previous?.Response ?? ProcedureResponse.Auto,
                        MaximumRows = previous?.MaximumRows ?? 1000, PendingSource = null,
                        CodePath = null, AllowAnonymousPost = previous?.AllowAnonymousPost ?? false, RenameFromRevision = null,
                    });
                    await VerifyAsync(imported, file);
                    await store.SaveAsync(file, Replace(file, Stamp(imported, previous)), ct);
                    break;
                case "register":
                case "save":
                case "overwrite":
                    var submitted = request.Definition ?? previous ?? throw new ArgumentException("Supply the procedure definition.");
                    if (submitted.Name != name || previous != null && previous.Name != name) throw new ArgumentException("Use Rename to change the name.");
                    if (operation == "register" && (previous != null || submitted.Location != ProcedureLocation.CSharp))
                        throw new ArgumentException("Choose an unregistered C# class.");
                    if (operation == "overwrite" && (previous == null || previous.Location != ProcedureLocation.Database))
                        throw new ArgumentException("Select a database entry before overwriting.");
                    if (operation == "overwrite")
                    {
                        // An overwrite confirms a particular saved source and target, never a new
                        // connection, schema or unpreviewed change supplied with the confirmation.
                        submitted = previous!;
                        if (request.Code != null && request.Code != submitted.PendingSource && request.Code != submitted.DeployedSource)
                            throw new ProcedureConflictException("The overwrite source changed. Reload the procedure.");
                    }
                    await SaveAsync(file, submitted, previous, request.Code ?? previous?.DeployedSource, ct,
                        overwriteTarget: expectedTarget, registration: operation == "register" ? request : null,
                        replacementToken: request.ReplacementToken);
                    break;
                default: throw new ArgumentException("Unknown procedure or operation.");
            }
            success = true;
            return await SnapshotAsync(ct, outcomes);
        }
        catch (PostgresReplacementRequiredException replacement)
        {
            operation = "preview replacement";
            success = true;
            return new { replacementPreview = replacement.Preview };
        }
        finally
        {
            catalog.Invalidate();
            store.Gate.Release();
            await AuditAsync(operation, name, success, request.Definition ?? previous);
        }
    }

    private static string DefinitionRevision(ProcedureDefinition definition)
        => ProcedureStore.Hash(JsonSerializer.Serialize(definition, ProcedureStore.Json));

    private async Task<ProcedureFile> SaveAsync(ProcedureFile file, ProcedureDefinition submitted, ProcedureDefinition? previous,
        string? code, CancellationToken ct, DatabaseProcedureObservation? overwriteTarget = null,
        ProcedureChange? registration = null, string? replacementToken = null, ProcedureDefinition? renameSource = null)
    {
        var csharp = submitted.Location == ProcedureLocation.CSharp;
        var old = previous?.Location == submitted.Location ? previous : null;
        var p = submitted with
        {
            CodePath = csharp ? old?.CodePath ?? (registration != null ? CodeFolder.Normalize(submitted.CodePath, true) : CodePath(submitted.Name)) : null,
            Schema = csharp || string.IsNullOrWhiteSpace(submitted.Schema) ? null : submitted.Schema.Trim(),
            Connection = csharp || string.IsNullOrWhiteSpace(submitted.Connection) ? null : submitted.Connection.Trim(), ObjectKind = old?.ObjectKind, ObjectName = old?.ObjectName,
            IdentityArguments = old?.IdentityArguments, CatalogSha256 = old?.CatalogSha256, Dialect = old?.Dialect,
            DeployedSource = old?.DeployedSource, PendingSource = null, SourceSha256 = old?.SourceSha256,
            Parameters = [], Columns = [], RenameFromRevision = renameSource == null ? null : DefinitionRevision(renameSource),
        };
        await VerifyAsync(p, file);
        if (csharp)
        {
            if (!compilation.CanCompile) throw new ProcedureConflictException("C# compilation is unavailable.");
            var folder = compilation.Folder;
            var path = p.CodePath!;
            if (file.Entries.Any(e => e != old && path.Equals(e.CodePath, StringComparison.OrdinalIgnoreCase)))
                throw new ProcedureConflictException("Another procedure already owns that file.");
            var original = registration != null || old != null && File.Exists(folder.Resolve(path, true))
                ? await folder.ReadAsync(path, ct) : null;
            if (registration != null)
            {
                if (!Path.GetFileNameWithoutExtension(path).Equals(p.Name, StringComparison.Ordinal))
                    throw new ArgumentException("The class name must match the file name.");
                code ??= original;
                if ((registration.ExpectedSourceSha256 != null || code != original)
                    && registration.ExpectedSourceSha256 != ProcedureStore.Hash(original!))
                    throw new ProcedureConflictException("The C# file changed. Reload it before registering.");
            }
            if (code == null) throw new ArgumentException("Supply the C# source.");
            var changed = code != original;
            if (changed) await folder.WriteAsync(path, code, original == null, ct);
            try
            {
                compilation.Begin();
                await compilation.WaitForStartupAsync(ct);
                var status = await compilation.CompileAsync("procedure save", ct);
                if (!status.Succeeded) throw new InvalidOperationException(string.Join(Environment.NewLine, status.Diagnostics.Select(d => $"{d.File} ({d.Line},{d.Column}): {d.Message}")));
                p = validator.Validate(CSharpProcedureExecutor.Describe(p, compilation.Serving));
                return await store.SaveAsync(file, Replace(file, Stamp(p, previous)), ct);
            }
            catch
            {
                if (changed)
                {
                    if (original == null) folder.Delete(path);
                    else await folder.WriteAsync(path, original, false, CancellationToken.None);
                    await compilation.CompileAsync("procedure rollback", CancellationToken.None, force: true);
                }
                throw;
            }
        }
        if (string.IsNullOrWhiteSpace(code)) throw new ArgumentException("Supply a database definition.");
        try
        {
            p = validator.Validate(await database.DeployAsync(p, code, old, overwriteTarget != null, ct,
                expectedTarget: overwriteTarget, replacementToken: replacementToken, renameSource: renameSource));
        }
        catch (Exception error) when (error is not (OperationCanceledException or ProcedureConflictException or PostgresReplacementRequiredException)
            && renameSource == null && (old != null || previous == null))
        {
            var failed = old ?? p with { Method = null, Route = null, Callers = null };
            await store.SaveAsync(file, Replace(file, Stamp(failed with { PendingSource = code }, old)), CancellationToken.None);
            throw;
        }
        return await store.SaveAsync(file, Replace(file, Stamp(p, previous)), CancellationToken.None);
    }

    private async Task DropAsync(ProcedureDefinition p, CancellationToken ct)
    {
        if (p.Location == ProcedureLocation.Database) await database.DeleteAsync(p, ct);
        else
        {
            if (!compilation.CanCompile) throw new ProcedureConflictException("C# compilation is unavailable.");
            var source = await compilation.Folder.ReadAsync(p.CodePath!, ct);
            compilation.Folder.Delete(p.CodePath!);
            try
            {
                var status = await compilation.CompileAsync("procedure delete", CancellationToken.None, force: true);
                if (!status.Succeeded) throw new InvalidOperationException("Deleting this file breaks the C# compilation.");
            }
            catch
            {
                await compilation.Folder.WriteAsync(p.CodePath!, source, true, CancellationToken.None);
                await compilation.CompileAsync("restore procedure", CancellationToken.None, force: true);
                throw;
            }
        }
    }

    private async Task RenameAsync(ProcedureFile file, ProcedureDefinition old, ProcedureChange change, CancellationToken ct)
    {
        var name = change.NewName ?? throw new ArgumentException("Choose the new name.");
        if (old.Location == ProcedureLocation.Database)
        {
            if (old.PendingSource != null || old.DeployedSource == null || ProcedureStore.Hash(old.DeployedSource) != old.SourceSha256)
                throw new ProcedureConflictException("Reconcile the pending database definition before renaming.");
            await database.RequireCurrentAsync(old, ct);
        }
        var original = DefinitionRevision(old);
        var staged = file;
        if (file.Find(name) is { } existing)
        {
            if (existing.RenameFromRevision != original || existing.Route != null || existing.Name != name)
                throw new ProcedureConflictException("That procedure name is already in use.");
        }
        else
        {
            var next = old with { Name = name, Route = null, Method = null };
            var code = old.Location == ProcedureLocation.CSharp
                ? CSharpProcedureExecutor.Rename(await compilation.Folder.ReadAsync(old.CodePath!, ct), old.Name, name)
                : DatabaseProcedureExecutor.Rename(old, name);
            staged = await SaveAsync(file, next, null, code, ct, renameSource: old);
        }
        catalog.Invalidate();
        var checkedSnapshot = await catalog.LoadAsync(ct, true);
        var checkedTarget = checkedSnapshot.Find(name);
        if (old.Location == ProcedureLocation.Database && checkedSnapshot.Find(old.Name)?.State != "Ready")
            throw new ProcedureConflictException("The original database routine changed. Reconcile it before renaming.");
        if (checkedTarget is not { State: "Ready" } || checkedTarget.Definition.SourceSha256 != staged.Find(name)?.SourceSha256)
            throw new ProcedureConflictException("The staged replacement changed. Verify it before retrying.");
        var replacement = validator.Validate(staged.Find(name)! with { Method = old.Method, Route = old.Route, RenameFromRevision = null });
        if (change.UpdateReferences)
        {
            await usages.RewriteAsync(old.Name, name, change.Usages, ct);
            if (old.Location == ProcedureLocation.Database)
            {
                await database.RequireCurrentAsync(old, ct);
                await database.RequireCurrentAsync(replacement, ct);
            }
        }
        // Switch the route exactly once. Keep the old registration until its verified target is removed.
        var retired = old with { Method = null, Route = null };
        var switched = await store.SaveAsync(staged, Replace(staged, replacement).Select(e => e.Name == old.Name ? retired : e), ct);
        try
        {
            await DropAsync(old, ct);
            await store.SaveAsync(switched, switched.Entries.Where(e => e.Name != old.Name), CancellationToken.None);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            throw new ProcedureConflictException($"Renamed to {name}. Check the old implementation and remove {old.Name} manually.");
        }
    }
}
