using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;
using AurorisNet.AppBlocks.Procedures;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Options;

namespace AurorisNet.AppBlocks.Code;

public sealed class CodeOptions
{
    public const string Section = "AppBlocks";
    /// <summary>The C# folder, relative to the content root unless rooted. Keep it equal to the <c>AppBlocksCodeDirectory</c> MSBuild property.</summary>
    public string CodeDirectory { get; set; } = CodeFolder.DefaultDirectory;
    /// <summary>
    /// Allows runtime C# compilation outside the Development environment for the installed Code plugin.
    /// Defaults to false.
    /// </summary>
    public bool EnableRuntimeCompilation { get; set; }
}

public sealed class CodeSettings
{
    public const string Section = "AppBlocks:Code";
    public bool CSharp { get; set; } = true;
    public bool ReadOnly { get; set; }
    public int MaxFileBytes { get; set; } = CodeFolder.MaxFileBytes;
    public int MaxFiles { get; set; } = CodeFolder.MaxFiles;
}

/// <summary>The extension points AppBlocks reads from the compiled folder, in the order the section lists them.</summary>
public static class CodeExtensionPoints
{
    public static readonly Type[] All = [typeof(IFormResource), typeof(IDataSourceHandler), typeof(IDataSourcePolicy), typeof(IBindVariableProvider), typeof(IProcedurePolicy)];
}

/// <summary>
/// One compiled folder in its own collectible load context: the classes it has for each extension point, and when it was made. Number 0 is
/// the folder with nothing compiled, before the first compilation or when it has no files.
/// </summary>
public sealed class CodeGeneration
{
    internal CodeGeneration(int number, Assembly? assembly, AssemblyLoadContext? context, DateTimeOffset compiled,
        Func<string, (string? File, int Line)?>? locate = null)
    {
        Number = number; Assembly = assembly; Context = context; Compiled = compiled;
        var types = assembly is null ? [] : Loadable(assembly);
        TypeFiles = types.Where(t => t.FullName is not null).ToDictionary(t => t, t => locate?.Invoke(t.FullName!)?.File);
        Implementations = CodeExtensionPoints.All.ToDictionary(point => point, point => (IReadOnlyList<Type>)types
            .Where(type => type.IsClass && !type.IsAbstract && !type.ContainsGenericParameters && type.IsVisible && point.IsAssignableFrom(type))
            .OrderBy(type => type.FullName, StringComparer.Ordinal).ToArray());
        Hidden = types.Where(type => type.IsClass && !type.IsAbstract && !type.IsVisible && !type.Name.StartsWith('<') && CodeExtensionPoints.All.Any(point => point.IsAssignableFrom(type))).ToArray();
    }

    internal static CodeGeneration Empty { get; } = new(0, null, null, DateTimeOffset.MinValue);

    public int Number { get; }
    public Assembly? Assembly { get; }
    internal AssemblyLoadContext? Context { get; }
    internal Task Registration { get; set; } = Task.CompletedTask;
    internal string Fingerprint { get; set; } = "";
    internal IReadOnlyDictionary<string, string?> SourceFiles { get; set; } = new Dictionary<string, string?>();
    internal IReadOnlyDictionary<Type, string?> TypeFiles { get; }
    internal JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
    private readonly Lock lifetime = new();
    private int leases;
    private bool retired;
    internal IDisposable Acquire()
    {
        lock (lifetime) { leases++; return new Lease(this); }
    }
    private sealed class Lease(CodeGeneration owner) : IDisposable
    {
        private CodeGeneration? current = owner;
        public void Dispose() { Interlocked.Exchange(ref current, null)?.Release(); }
    }
    private void Release()
    {
        lock (lifetime) { leases--; if (retired && leases == 0) Context?.Unload(); }
    }
    internal void Retire()
    {
        lock (lifetime) { retired = true; if (leases == 0) Context?.Unload(); }
    }
    public DateTimeOffset Compiled { get; }
    /// <summary>The public classes implementing each of <see cref="CodeExtensionPoints.All"/>, in name order.</summary>
    public IReadOnlyDictionary<Type, IReadOnlyList<Type>> Implementations { get; }
    /// <summary>Classes implementing an extension point that are not public, which AppBlocks therefore never uses.</summary>
    internal IReadOnlyList<Type> Hidden { get; }
    /// <summary>What is wrong with each access policy that could not be constructed when this generation was registered.</summary>
    internal IReadOnlyList<string> UnusablePolicies { get; set; } = [];
    public IReadOnlyList<Type> Of(Type point) => Implementations.TryGetValue(point, out var types) ? types : [];

    private static Type[] Loadable(Assembly assembly)
    {
        try { return assembly.GetTypes(); }
        catch (ReflectionTypeLoadException error) { return error.Types.OfType<Type>().ToArray(); }
    }
}

/// <summary>Where the folder stands: whether it can compile, the last attempt's messages, and the generation serving requests.</summary>
public sealed record CodeStatus(bool CanCompile, string Root, bool Succeeded, DateTimeOffset? Attempted, int Generation, DateTimeOffset? Compiled,
    IReadOnlyList<CodeDiagnostic> Diagnostics, IReadOnlyList<CodeClass> Classes)
{
    public string Package => RoslynCompiler.Package;
}

/// <summary>A compiled class AppBlocks uses, with the extension point and alias it was found under.</summary>
public sealed record CodeClass(string Type, string ExtensionPoint, string? Alias, string? File, int Line);

/// <summary>
/// Compiles the C# folder at run time, the way Umbraco's development mode compiles Razor views: the whole folder into one assembly in a
/// collectible load context, referencing the framework and the application's loaded assemblies, again on every save and, debounced, on every
/// change the file watcher sees. A generation serves until the next one compiles without errors, so a broken save never takes working classes
/// away. The previous context is then unloaded, which the runtime completes only once nothing holds its types, so unloading is not guaranteed:
/// a static cache or a running request that still references an old class keeps its assembly in memory.
/// With runtime compilation disabled, the folder supplies no classes to the site.
/// </summary>
public sealed partial class CodeCompilation : IHostedService, IDisposable
{
    internal static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(400);
    /// <summary>Set while compiled classes are made to check them, when the generation they belong to is already serving.</summary>
    private static readonly AsyncLocal<bool> registering = new();

    private readonly ICodeCompiler? compiler;
    private readonly IServiceScopeFactory scopes;
    private readonly ILogger<CodeCompilation> logger;
    private readonly SemaphoreSlim compiling = new(1, 1);
    private readonly Lock watching = new();
    private readonly CancellationTokenSource shutdown = new();
    private int active;
    private bool disposed;
    private volatile CodeGeneration serving = CodeGeneration.Empty;
    private volatile CodeStatus status;
    private volatile IReadOnlyDictionary<Type, string> uncompiledPolicies = new Dictionary<Type, string>();
    private Task? initial;
    private string? attemptedHash;
    private long sourceCheck;
    private Task<CodeStatus>? registration;
    private FileSystemWatcher? watcher;
    private Timer? debounce;
    /// <summary>The folders below the depth limit that the log has already named.</summary>
    private readonly HashSet<string> unreadReported = new(StringComparer.OrdinalIgnoreCase);

    public CodeCompilation(IHostEnvironment environment, IOptions<CodeOptions> options, IOptions<CodeSettings> settings,
        RoslynAvailability availability, IServiceScopeFactory scopes, ILogger<CodeCompilation> logger)
        : this(new CodeFolder(Path.Combine(environment.ContentRootPath, string.IsNullOrWhiteSpace(options.Value.CodeDirectory)
                ? CodeFolder.DefaultDirectory : options.Value.CodeDirectory), settings.Value.MaxFileBytes, settings.Value.MaxFiles),
            availability.Available ? RoslynProbe.CreateCompiler() : null, scopes, logger)
    {
        Availability = availability;
        ReadOnly = settings.Value.ReadOnly;
    }

    internal CodeCompilation(CodeFolder folder, ICodeCompiler? compiler, IServiceScopeFactory scopes, ILogger<CodeCompilation> logger)
    {
        Folder = folder; this.compiler = compiler; this.scopes = scopes; this.logger = logger;
        Availability = new(compiler is not null, null, compiler is null ? "C# compiler unavailable." : null);
        status = new(CanCompile, folder.Root, true, null, 0, null, [], []);
    }

    public CodeFolder Folder { get; }
    public RoslynAvailability Availability { get; }
    public bool ReadOnly { get; }
    /// <summary>Whether runtime compilation is enabled for this site.</summary>
    public bool CanCompile => compiler is not null;
    public CodeStatus Status => status;
    internal long SourceCheck => Interlocked.Read(ref sourceCheck);
    internal CodeGeneration CurrentGeneration => serving;

    /// <summary>
    /// The file that appears to hold a policy of this kind and is in no compiled generation, or null. Nobody can say what such a policy
    /// would refuse, so what it governs is refused until it compiles. The test reads the source text, because a folder that does not compile
    /// has no types to ask.
    /// </summary>
    internal string? UncompiledPolicy(Type point) => uncompiledPolicies.GetValueOrDefault(point);

    /// <summary>Says what an access policy that cannot run means for the site, for the log, the section and the health check.</summary>
    internal static string PolicyConsequence(Type point) => point == typeof(IProcedurePolicy)
        ? "Every procedure is refused until it can run." : "Every data source operation is refused until it can run.";

    internal IReadOnlyList<(string File, string Message)> UncompiledPolicyProblems()
        => uncompiledPolicies.Select(found => (found.Value, $"{found.Value} holds an access policy that is not compiled. {PolicyConsequence(found.Key)}")).ToArray();

    [GeneratedRegex(@"\bI(?:Scoped)?DataSourcePolicy\b")]
    private static partial Regex DataSourcePolicyName { get; }
    [GeneratedRegex(@"\bIProcedurePolicy\b")]
    private static partial Regex ProcedurePolicyName { get; }
    // A policy may extend a base class of the site's own, whose name is the only sign of it here.
    [GeneratedRegex(@"\b(?:class|record)\s+\w[^{;]*:[^{;]*?\b(?!IProcedurePolicy\b|I(?:Scoped)?DataSourcePolicy\b)\w*Policy\b")]
    private static partial Regex PolicyBaseClass { get; }

    private static Dictionary<Type, string> PoliciesIn(IEnumerable<(string File, string Text)> files)
    {
        var found = new Dictionary<Type, string>();
        foreach (var (file, text) in files)
        {
            var inherited = PolicyBaseClass.IsMatch(text);
            if (inherited || DataSourcePolicyName.IsMatch(text)) found.TryAdd(typeof(IDataSourcePolicy), file);
            if (inherited || ProcedurePolicyName.IsMatch(text)) found.TryAdd(typeof(IProcedurePolicy), file);
        }
        return found;
    }

    // A file left out for its size or the folder's file limit is still read for a policy, since the site runs without it.
    private IEnumerable<(string File, string Text)> LeftOut(IEnumerable<CodeDiagnostic> skipped)
    {
        foreach (var file in skipped.Select(d => d.File).OfType<string>())
        {
            string text;
            try { text = File.ReadAllText(Folder.Resolve(file, file: true)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or CodePathException) { continue; }
            yield return (file, text);
        }
    }

    /// <summary>Looks for policies in a folder that this site has no compiler for. Nothing watches such a folder, so startup and the health check ask.</summary>
    internal async Task CheckUncompiledPoliciesAsync(CancellationToken ct)
    {
        if (CanCompile) return;
        if (!Folder.Exists) { uncompiledPolicies = new Dictionary<Type, string>(); return; }
        var (sources, skipped, _) = await ReadSourcesAsync(ct);
        uncompiledPolicies = PoliciesIn(sources.Select(s => (Folder.Relative(s.Path), s.Text)).Concat(LeftOut(skipped)));
    }

    private void LogUncompiledPolicies()
    {
        foreach (var (_, message) in UncompiledPolicyProblems()) logger.LogError("C# folder: {Problem}", message);
    }

    /// <summary>The generation serving requests, waiting for the first compilation of an existing folder to finish.</summary>
    public CodeGeneration Serving
    {
        get
        {
            // A class made by Register may ask a registry for its peers; the compilation it would wait for is the one making it.
            if (registering.Value || Volatile.Read(ref initial) is not { IsCompleted: false } pending) return serving;
            pending.GetAwaiter().GetResult();
            return serving;
        }
    }

    // A save and startup can share one registration task. Await startup before reading Serving
    // so an inline continuation never blocks the thread that must complete startup.
    internal Task WaitForStartupAsync(CancellationToken ct)
        => registering.Value || Volatile.Read(ref initial) is not { IsCompleted: false } pending
            ? Task.CompletedTask : pending.WaitAsync(ct);

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (Availability.Available)
            logger.LogInformation("AppBlocks C# compiler available: Roslyn {Version}.", Availability.Version);
        else if (Folder.Files().Count > 0)
        {
            logger.LogWarning("AppBlocks C# files cannot run. {Reason}", Availability.Reason);
            try { await CheckUncompiledPoliciesAsync(cancellationToken); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Unreadable(error); }
            LogUncompiledPolicies();
        }
        if (CanCompile && Folder.Exists) Begin();
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        StopWatching();
        return Task.CompletedTask;
    }

    /// <summary>Starts watching and compiling a folder that exists, once: called on startup and after the write that creates the folder.</summary>
    internal void Begin()
    {
        if (!CanCompile || !Folder.Exists) return;
        lock (watching)
        {
            if (disposed || watcher is not null) return;
            Volatile.Write(ref initial, Task.Run(async () => {
                try { await CompileAsync("startup", CancellationToken.None); }
                catch (Exception error)
                {
                    logger.LogError(error, "The C# folder could not be compiled on startup.");
                    LogUncompiledPolicies();
                }
            }));
            try
            {
                watcher = new FileSystemWatcher(Folder.Root) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size };
                watcher.Changed += Changed; watcher.Created += Changed; watcher.Deleted += Changed; watcher.Renamed += Changed;
                watcher.Error += (_, args) => { logger.LogWarning(args.GetException(), "The C# folder watcher failed; the folder is compiled again on the next save."); Changed(this, null!); };
                watcher.EnableRaisingEvents = true;
            }
            catch (Exception error) when (error is IOException or ArgumentException or PlatformNotSupportedException)
            {
                logger.LogWarning(error, "The C# folder {Root} cannot be watched; it is compiled on each save from the backoffice.", Folder.Root);
            }
        }
    }

    private void Changed(object sender, FileSystemEventArgs? args)
    {
        lock (watching)
        {
            if (disposed) return;
            debounce ??= new Timer(_ => _ = CompileAsync("file change", CancellationToken.None).ContinueWith(task => logger.LogError(task.Exception, "The C# folder could not be compiled."), TaskContinuationOptions.OnlyOnFaulted));
            debounce.Change(Debounce, Timeout.InfiniteTimeSpan);
        }
    }

    private void StopWatching()
    {
        lock (watching)
        {
            watcher?.Dispose(); watcher = null;
            debounce?.Dispose(); debounce = null;
        }
    }

    public void Dispose()
    {
        lock (watching)
        {
            if (disposed) return;
            disposed = true;
            StopWatching();
            active++;
        }
        try { shutdown.Cancel(); }
        finally
        {
            lock (watching) { active--; DisposeIfIdle(); }
        }
    }

    private void DisposeIfIdle()
    {
        if (disposed && active == 0)
        {
            compiling.Dispose();
            shutdown.Dispose();
        }
    }

    /// <summary>
    /// Compiles the folder unless it is unchanged since the last attempt, and swaps in the result if it has no errors. A folder with no files
    /// compiles to nothing, which takes every compiled class away.
    /// </summary>
    public async Task<CodeStatus> CompileAsync(string reason, CancellationToken ct, bool force = false)
    {
        lock (watching)
        {
            if (disposed) throw new OperationCanceledException();
            active++;
        }
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, shutdown.Token);
            var completion = await StartCompilationAsync(reason, linked.Token, force);
            return await completion.WaitAsync(linked.Token);
        }
        finally { lock (watching) { active--; DisposeIfIdle(); } }
    }

    // Select and publish a generation under the lock. Concurrent saves of the same inputs share its registration task.
    private async Task<Task<CodeStatus>> StartCompilationAsync(string reason, CancellationToken ct, bool force)
    {
        if (compiler is null) return Task.FromResult(status);
        await compiling.WaitAsync(ct);
        try
        {
            List<(string Path, string Text)> sources;
            List<CodeDiagnostic> skipped;
            string hash;
            try { (sources, skipped, hash) = await ReadSourcesAsync(ct); }
            catch (Exception error) when (serving.Assembly is null && error is IOException or UnauthorizedAccessException) { Unreadable(error); throw; }
            Interlocked.Increment(ref sourceCheck);
            if (!force && hash == attemptedHash)
                return registration is not null && !registering.Value ? registration : Task.FromResult(status);
            attemptedHash = hash;
            var started = DateTimeOffset.UtcNow;
            var unread = LeftOut(skipped).ToArray();
            var leftOut = PoliciesIn(unread);
            // Until a first build succeeds, no policy in the folder runs, whether this attempt fails, throws or is cancelled.
            if (serving.Assembly is null) uncompiledPolicies = PoliciesIn(sources.Select(s => (Folder.Relative(s.Path), s.Text)).Concat(unread));
            if (sources.Count == 0)
            {
                Swap(CodeGeneration.Empty);
                uncompiledPolicies = leftOut;
                logger.LogInformation("The C# folder has no files to compile ({Reason}); no compiled classes are in use.", reason);
                registration = null;
                return Task.FromResult(status = new(true, Folder.Root, true, started, 0, null, skipped, []));
            }
            var number = serving.Number + 1;
            RoslynOutput output;
            try { output = await Task.Run(() => compiler.Compile($"AppBlocks.Code.{number}", sources, Folder.Relative, ct), ct); }
            catch
            {
                // A compile that did not finish, cancelled with its request or failed, is no attempt: the next change compiles again.
                attemptedHash = null;
                throw;
            }
            if (output.Image is null)
            {
                registration = null;
                var errors = output.Diagnostics.Count(d => d.IsError);
                logger.LogWarning("The C# folder did not compile ({Reason}): {Errors} error(s). Generation {Generation} stays in use.", reason, errors, serving.Number);
                foreach (var diagnostic in output.Diagnostics.Where(d => d.IsError))
                {
                    if (diagnostic.File is { } file)
                        logger.LogError("{File}({Line},{Column}): error {Id}: {Message}", Path.Combine(Folder.Root, file), diagnostic.Line, diagnostic.Column, diagnostic.Id, diagnostic.Message);
                    else
                        logger.LogError("CSC : error {Id}: {Message}", diagnostic.Id, diagnostic.Message);
                }
                LogUncompiledPolicies();
                return Task.FromResult(status = status with { Succeeded = false, Attempted = started, Diagnostics = [.. skipped, .. output.Diagnostics, .. PolicyDiagnostics()] });
            }
            var context = new AssemblyLoadContext($"AppBlocks.Code.{number}", isCollectible: true);
            using var image = new MemoryStream(output.Image);
            using var symbols = new MemoryStream(output.Symbols!);
            var generation = new CodeGeneration(number, context.LoadFromStream(image, symbols), context, DateTimeOffset.UtcNow, output.Locate) { Fingerprint = hash, SourceFiles = sources.ToDictionary(s => Folder.Relative(s.Path), s => (string?)s.Text, StringComparer.OrdinalIgnoreCase) };
            Swap(generation);
            uncompiledPolicies = leftOut;
            LogUncompiledPolicies();
            lock (watching) active++;
            registration = Task.Run(async () =>
            {
                try { return await DescribeAsync(generation, started, output, skipped, reason, sources.Count); }
                finally { lock (watching) { active--; DisposeIfIdle(); } }
            });
            generation.Registration = registration;
            return registration;
        }
        finally { compiling.Release(); }
    }

    private IEnumerable<CodeDiagnostic> PolicyDiagnostics()
        => UncompiledPolicyProblems().Select(problem => new CodeDiagnostic(CodeDiagnostic.Error, "AB0006", problem.Message, problem.File, 1, 1));

    private void Unreadable(Exception error)
    {
        uncompiledPolicies = new Dictionary<Type, string> { [typeof(IDataSourcePolicy)] = Folder.Root, [typeof(IProcedurePolicy)] = Folder.Root };
        logger.LogError(error, "The C# folder {Root} cannot be read, so whether it holds an access policy is unknown. Data source operations and procedures are refused until it can be.", Folder.Root);
    }

    // Registry metadata can change before the debounced compiler sees a source edit.
    internal async Task<bool> HasCurrentSourcesAsync(CodeGeneration generation, CancellationToken ct)
        => generation.Assembly is not null && (await ReadSourcesAsync(ct)).Hash == generation.Fingerprint;

    private async Task<(List<(string Path, string Text)> Sources, List<CodeDiagnostic> Skipped, string Hash)> ReadSourcesAsync(CancellationToken ct)
    {
        var sources = new List<(string Path, string Text)>();
        // A file left out is reported and the rest compile, so one file the folder cannot take does not hold back every other change.
        var skipped = new List<CodeDiagnostic>();
        var scan = Folder.Scan();
        ReportUnread(scan.Unread);
        foreach (var entry in scan.Entries.Where(entry => !entry.IsFolder))
        {
            if (sources.Count >= Folder.FilesLimit) { skipped.Add(new(CodeDiagnostic.Warning, "AB0102", $"The file is left out: the folder exceeds {Folder.FilesLimit} files.", entry.Path, 1, 1)); continue; }
            if (entry.Size > Folder.FileByteLimit) { skipped.Add(new(CodeDiagnostic.Warning, "AB0100", $"The file is left out: it is larger than {Folder.FileByteLimit / 1024} KB.", entry.Path, 1, 1)); continue; }
            string full;
            try { full = Folder.Resolve(entry.Path, file: true); }
            catch (CodePathException error) { skipped.Add(new(CodeDiagnostic.Warning, "AB0101", "The file is left out: " + error.Message, entry.Path, 1, 1)); continue; }
            sources.Add((full, await File.ReadAllTextAsync(full, ct)));
        }
        // What is left out counts too, so a file growing past the limit is reported although nothing compiled has changed.
        var hash = Hash([.. sources.Select(s => (Folder.Relative(s.Path), s.Text)), .. skipped.Select(d => ("\0" + d.File, d.Message))]);
        return (sources, skipped, hash);
    }

    // A folder below the depth the C# folder reads is said once, when it is first seen, and again only if it goes and comes back:
    // the sources are read on every compile and before a compiled class is used.
    private void ReportUnread(IReadOnlyList<string> folders)
    {
        lock (unreadReported)
        {
            unreadReported.IntersectWith(folders);
            foreach (var folder in folders)
                if (unreadReported.Add(folder))
                    logger.LogWarning("The C# folder does not read {Folder}: folders nest at most {Depth} deep, so what it holds is neither listed nor compiled. Move its files up.",
                        Path.Combine(Folder.Root, folder), CodeFolder.MaxDepth);
        }
    }

    // User constructors may resolve other services or initiate compilation. This task owns no compile lock while running them.
    private async Task<CodeStatus> DescribeAsync(CodeGeneration generation, DateTimeOffset started, RoslynOutput output, List<CodeDiagnostic> skipped, string reason, int fileCount)
    {
        var (classes, registration) = await RegisterAsync(generation, output.Locate);
        var diagnostics = skipped.Concat(output.Diagnostics).Concat(registration).Concat(PolicyDiagnostics()).ToArray();
        logger.LogInformation("Compiled the C# folder ({Reason}) into generation {Generation}: {Files} file(s), {Classes} class(es) in use, {Warnings} warning(s).",
            reason, generation.Number, fileCount, classes.Count, diagnostics.Count(d => !d.IsError));
        foreach (var problem in registration)
            logger.Log(generation.UnusablePolicies.Contains(problem.Message) ? LogLevel.Error : LogLevel.Warning,
                "C# folder: {File}({Line}): {Message}", problem.File, problem.Line, problem.Message);
        Task<CodeStatus>? newer;
        await compiling.WaitAsync(shutdown.Token);
        try
        {
            if (ReferenceEquals(serving, generation))
            {
                // A newer failed attempt keeps serving this generation, along with its own diagnostics.
                status = this.registration is null
                    ? status with { Generation = generation.Number, Compiled = generation.Compiled, Classes = classes }
                    : new(true, Folder.Root, true, started, generation.Number, generation.Compiled, diagnostics, classes);
            }
            newer = ReferenceEquals(serving, generation) ? null : this.registration;
            if (newer is null) return status;
        }
        finally { compiling.Release(); }
        return await newer;
    }

    private void Swap(CodeGeneration next)
    {
        var previous = serving;
        serving = next;
        if (previous.Context is { } context && previous != next)
        {
            _ = previous.Registration.ContinueWith(_ =>
            {
                // Registration may still be constructing classes that load dependencies from this context.
                try { previous.Retire(); }
                catch (InvalidOperationException error) { logger.LogDebug(error, "Generation {Generation} could not be unloaded.", previous.Number); }
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    /// <summary>
    /// Makes each compiled class once, in a scope of its own, to read its alias and report what AppBlocks will not use: a class that is not
    /// public, one that cannot be constructed, an alias that is not one, or an alias that code compiled into the site, or an earlier class, already has.
    /// </summary>
    private async Task<(IReadOnlyList<CodeClass> Classes, IReadOnlyList<CodeDiagnostic> Problems)> RegisterAsync(CodeGeneration generation, Func<string, (string? File, int Line)?> locate)
    {
        var classes = new List<CodeClass>();
        var problems = new List<CodeDiagnostic>();
        var policies = new List<string>();
        CodeDiagnostic Problem(Type type, string id, string message)
        {
            var (file, line) = locate(type.FullName!) ?? (null, 0);
            return new(CodeDiagnostic.Error, id, message, file, line, 1);
        }
        foreach (var type in generation.Hidden) problems.Add(Problem(type, "AB0001", $"{type.Name} implements an AppBlocks extension point but is not public, so AppBlocks does not use it."));
        registering.Value = true;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var taken = new Dictionary<Type, HashSet<string>> {
                [typeof(IFormResource)] = services.GetServices<IFormResource>().Select(r => r.Alias).ToHashSet(StringComparer.Ordinal),
                [typeof(IDataSourceHandler)] = services.GetServices<IDataSourceHandler>().Select(h => h.Alias).ToHashSet(StringComparer.Ordinal),
            };
            var seen = new Dictionary<Type, HashSet<string>> { [typeof(IFormResource)] = new(StringComparer.Ordinal), [typeof(IDataSourceHandler)] = new(StringComparer.Ordinal) };
            foreach (var point in CodeExtensionPoints.All)
                foreach (var type in generation.Of(point))
                {
                    string? alias;
                    try
                    {
                        var instance = ActivatorUtilities.CreateInstance(services, type);
                        try
                        {
                            alias = instance switch
                            {
                                IFormResource resource when point == typeof(IFormResource) => resource.Alias,
                                IDataSourceHandler handler when point == typeof(IDataSourceHandler) => handler.Alias,
                                _ => null
                            };
                        }
                        finally
                        {
                            if (instance is IAsyncDisposable asyncDisposable) await asyncDisposable.DisposeAsync();
                            else (instance as IDisposable)?.Dispose();
                        }
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        var policy = point == typeof(IDataSourcePolicy) || point == typeof(IProcedurePolicy);
                        var message = policy
                            ? $"The access policy {type.Name} cannot be constructed. {PolicyConsequence(point)} {error.GetBaseException().Message}"
                            : $"{type.Name} cannot be constructed or inspected, so AppBlocks does not use it: {error.GetBaseException().Message}";
                        if (policy) policies.Add(message);
                        problems.Add(Problem(type, "AB0002", message));
                        continue;
                    }
                    var where = locate(type.FullName!);
                    if (alias is not null)
                    {
                        if (string.IsNullOrWhiteSpace(alias) || point == typeof(IDataSourceHandler) && !DataSourceDefinition.IsAlias(alias))
                        { problems.Add(Problem(type, "AB0003", $"{type.Name} has the alias '{alias}', which is not one: use letters, digits, '.', '-' and '_', starting with a letter.")); continue; }
                        if (taken[point].Contains(alias))
                        { problems.Add(Problem(type, "AB0004", $"{type.Name} has the alias {alias}, which a class compiled into the site already has. The site's class is used, not this one.")); continue; }
                        if (!seen[point].Add(alias))
                        { problems.Add(Problem(type, "AB0005", $"{type.Name} has the alias {alias}, which another class in this folder already has. The first by full name is used.")); continue; }
                    }
                    classes.Add(new(type.FullName!, point.Name, alias, where?.File, where?.Line ?? 0));
                }
            generation.UnusablePolicies = policies;
            return (classes, problems);
        }
        finally { registering.Value = false; }
    }

    private static string Hash(IEnumerable<(string Path, string Text)> sources)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (path, text) in sources.OrderBy(s => s.Path, StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(path)); hash.AppendData([0]);
            hash.AppendData(Encoding.UTF8.GetBytes(text)); hash.AppendData([0]);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
