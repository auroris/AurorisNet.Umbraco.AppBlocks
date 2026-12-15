using AurorisNet.AppBlocks.Api;
using AurorisNet.AppBlocks.Code;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Procedures;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AurorisNet.AppBlocks.Tests;

public sealed class ProcedureGenerationTests
{
    [Fact]
    public async Task Registry_changes_require_current_compiled_sources()
    {
        await using var site = new ProcedureSite();
        var ct = TestContext.Current.CancellationToken;
        const string source = "public sealed class Lookup { public int Execute() => 42; }";
        var lookup = Definition("Lookup") with { Callers = ProcedureCallers.SignedIn };
        var stable = Definition("Stable");
        var added = Definition("Added");
        await site.Compilation.Folder.WriteAsync(lookup.CodePath!, source, true, ct);
        await site.Compilation.Folder.WriteAsync(stable.CodePath!, "public sealed class Stable { public int Execute() => 1; }", true, ct);
        await site.Compilation.Folder.WriteAsync(added.CodePath!, "public sealed class Added { public int Execute() => 2; }", true, ct);
        await site.SaveAsync(ct, lookup, stable);
        Assert.True((await site.Compilation.CompileAsync("initial build", ct)).Succeeded);
        var initial = await site.Catalog.LoadAsync(ct);
        Assert.True(initial.Find(lookup.Name)!.Available);

        lookup = lookup with { Route = "moved-lookup" };
        await site.SaveAsync(ct, lookup, stable);
        var metadataOnly = await site.Catalog.LoadAsync(ct);
        Assert.Equal(initial.Generation, metadataOnly.Generation);
        Assert.Equal(lookup.Route, metadataOnly.Find(lookup.Name)!.Definition.Route);
        Assert.True(metadataOnly.Find(lookup.Name)!.Available);
        var originalHash = metadataOnly.Find(lookup.Name)!.Definition.SourceSha256;

        await site.Compilation.Folder.WriteAsync(lookup.CodePath!, source.Replace("42", "MissingSymbol"), false, ct);
        var anonymous = lookup with { Route = "public-lookup", Callers = ProcedureCallers.Anonymous };
        await site.SaveAsync(ct, anonymous, stable, added);
        var beforeBuild = await site.Catalog.LoadAsync(ct);
        Assert.False(beforeBuild.Find(lookup.Name)!.Available);
        Assert.True(beforeBuild.Find(stable.Name)!.Available);
        Assert.False(beforeBuild.Find(added.Name)!.Available);

        Assert.False((await site.Compilation.CompileAsync("broken external edit", ct)).Succeeded);
        var afterFailure = await site.Catalog.LoadAsync(ct, refresh: true);
        Assert.False(afterFailure.Find(lookup.Name)!.Available);
        Assert.True(afterFailure.Find(stable.Name)!.Available);
        Assert.False(afterFailure.Find(added.Name)!.Available);

        lookup = lookup with { Route = null, Method = null };
        await site.SaveAsync(ct, lookup, stable);
        var removedRoute = await site.Catalog.LoadAsync(ct);
        var kept = removedRoute.Find(lookup.Name)!;
        Assert.True(kept.Available);
        Assert.Null(kept.Definition.Route);
        Assert.Equal(ProcedureCallers.SignedIn, kept.Definition.Callers);
        Assert.Equal(originalHash, kept.Definition.SourceSha256);
        Assert.Null(removedRoute.Find(added.Name));

        site.Compilation.Folder.Delete(lookup.CodePath!);
        Assert.Equal("Missing", (await site.Catalog.LoadAsync(ct)).Find(lookup.Name)!.State);
        await site.Compilation.Folder.WriteAsync(lookup.CodePath!, source, true, ct);
        await site.SaveAsync(ct, anonymous, stable, added);
        Assert.True((await site.Compilation.CompileAsync("repaired sources", ct)).Succeeded);
        var repaired = await site.Catalog.LoadAsync(ct);
        Assert.True(repaired.Find(lookup.Name)!.Available);
        Assert.Equal(ProcedureCallers.Anonymous, repaired.Find(lookup.Name)!.Definition.Callers);
        Assert.True(repaired.Find(added.Name)!.Available);
    }

    [Fact]
    public async Task Http_result_signatures_are_rejected_before_planning_reads_or_writes()
    {
        await using var site = new ProcedureSite();
        var ct = TestContext.Current.CancellationToken;
        var methods = new Dictionary<string, string>
        {
            ["Immediate"] = "IResult Execute() => Results.Ok();",
            ["TaskResult"] = "Task<IResult> ExecuteAsync() => Task.FromResult(Results.Ok());",
            ["ValueTaskResult"] = "ValueTask<Microsoft.AspNetCore.Http.HttpResults.Ok> ExecuteAsync() => new(TypedResults.Ok());",
        };
        var entries = methods.Keys.Select(Definition).ToArray();
        foreach (var entry in entries)
            await site.Compilation.Folder.WriteAsync(entry.CodePath!, $"public sealed class {entry.Name} {{ public {methods[entry.Name]} }}", true, ct);
        await site.SaveAsync(ct, entries);
        var built = await site.Compilation.CompileAsync("HTTP result procedures", ct);
        Assert.True(built.Succeeded, string.Join("\n", built.Diagnostics));
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);
        foreach (var entry in entries)
        {
            Assert.True(site.Catalog.Describe(entry.Name) is { Available: true, HttpOnly: true });
            var call = "PROCEDURE " + entry.Name;
            var source = new DataSourceDefinition
            {
                Key = Guid.NewGuid(), Name = "Result", Alias = "result", Connection = ConnectionCatalog.ApplicationConnection,
                Source = call, Access = DataSourceAccess.NotPublic, Mapping = [new("data")],
            };
            foreach (var (operation, definition) in new[]
            {
                ("read", source),
                ("insert", source with { Source = "", AllowInsert = true, CustomStatements = new(Insert: call) }),
                ("update", source with { Source = "SELECT 1 AS ID", AllowUpdate = true, CustomStatements = new(Update: call) }),
                ("delete", source with { Source = "SELECT 1 AS ID", AllowDelete = true, CustomStatements = new(Delete: call) }),
            })
            {
                var errors = new List<string>();
                Assert.Null(DataSourcePlanner.Build(definition, SqlDialect.For(DatabaseDialect.Sqlite)!, connection, errors, procedures: site.Catalog));
                Assert.Contains($"The {operation} procedure {entry.Name} returns an HTTP result and cannot be used by a data source.", errors);
            }
        }
    }

    private sealed class ProcedureSite : IAsyncDisposable
    {
        private readonly DirectoryInfo root = SiteDiagnostics.CreateTempSubdirectory("procedure-generation-");
        private readonly ServiceProvider services = new ServiceCollection().BuildServiceProvider();
        private readonly ProcedureStore store;

        internal ProcedureSite()
        {
            var host = Host.CreateApplicationBuilder();
            host.Configuration["AppBlocks:DataRoot"] = root.FullName;
            store = new(host.Configuration, host.Environment);
            var scopes = services.GetRequiredService<IServiceScopeFactory>();
            Compilation = new(new CodeFolder(Path.Combine(root.FullName, "Code")), new RoslynCompiler(), scopes, NullLogger<CodeCompilation>.Instance);
            var validator = new ProcedureValidator(Options.Create(new ApiEndpointOptions()));
            Catalog = new(store, validator, Compilation, null!, null!, scopes, NullLogger<ProcedureCatalog>.Instance);
        }

        internal CodeCompilation Compilation { get; }
        internal ProcedureCatalog Catalog { get; }

        internal Task SaveAsync(CancellationToken ct, params ProcedureDefinition[] definitions)
            => store.SaveAsync(store.Read(), definitions, ct);

        public async ValueTask DisposeAsync()
        {
            Compilation.Dispose();
            await services.DisposeAsync();
            root.Delete(recursive: true);
        }
    }

    private static ProcedureDefinition Definition(string name)
        => new()
        {
            Name = name, Location = ProcedureLocation.CSharp, CodePath = name + ".cs",
            Method = ProcedureMethod.Get, Route = name.ToLowerInvariant(), Callers = ProcedureCallers.Anonymous,
        };
}
