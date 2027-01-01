using AurorisNet.AppBlocks.DataSources;

namespace AurorisNet.AppBlocks.Code;

/// <summary>
/// The compiled folder's classes for one request scope, made through <see cref="ActivatorUtilities"/> on the scope's provider so their
/// constructors take services as a registered class's would. Each extension point is made once per scope from the generation serving when
/// it is first asked for, so a recompile reaches the next request. A class that cannot be made is left out and logged; the section has
/// already reported it. An access policy that is left out refuses what it governs.
/// </summary>
public sealed class CompiledTypes(CodeCompilation compilation, IServiceProvider services, ILogger<CompiledTypes> logger) : ICompiledTypes, IDisposable, IAsyncDisposable
{
    private readonly Dictionary<Type, object> made = [];
    private readonly HashSet<Type> making = [];
    private readonly HashSet<Type> incomplete = [];
    private readonly List<object> disposables = [];

    /// <summary>
    /// The compiled classes implementing <typeparamref name="T"/>. A class whose constructor asks, through a registry, for the classes of its own
    /// extension point while they are being made gets none, rather than making itself again without end.
    /// </summary>
    public IReadOnlyList<T> Create<T>() where T : class => Create<T>(compilation.Serving);

    /// <summary>Whether a class of this extension point was left out because it could not be constructed.</summary>
    internal bool LeftOut<T>() => incomplete.Contains(typeof(T));

    internal IReadOnlyList<T> Create<T>(CodeGeneration generation) where T : class
    {
        if (made.TryGetValue(typeof(T), out var known)) return (IReadOnlyList<T>)known;
        if (!making.Add(typeof(T))) return [];
        try
        {
            var instances = new List<T>();
            foreach (var type in generation.Of(typeof(T)))
            {
                try
                {
                    var instance = (T)ActivatorUtilities.CreateInstance(services, type);
                    instances.Add(instance);
                    if (instance is IDisposable or IAsyncDisposable) disposables.Add(instance);
                }
                catch (Exception error)
                {
                    incomplete.Add(typeof(T));
                    logger.LogWarning(error, "The compiled class {Type} could not be constructed and is not used.", type.FullName);
                }
            }
            made[typeof(T)] = instances;
            return instances;
        }
        finally { making.Remove(typeof(T)); }
    }

    public void Dispose()
    {
        for (var i = disposables.Count - 1; i >= 0; i--)
        {
            if (disposables[i] is IDisposable disposable) disposable.Dispose();
        }
        disposables.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        for (var i = disposables.Count - 1; i >= 0; i--)
        {
            if (disposables[i] is IAsyncDisposable asyncDisposable) await asyncDisposable.DisposeAsync();
            else if (disposables[i] is IDisposable disposable) disposable.Dispose();
        }
        disposables.Clear();
    }
}

/// <summary>
/// Every compiled <see cref="IDataSourcePolicy"/> as one registered policy: like registered ones, each must allow the operation, and a
/// compiled <see cref="IScopedDataSourcePolicy"/> is skipped where its scope does not match. A policy that exists and cannot run, because it
/// is not compiled or cannot be constructed, refuses every operation: neither its rule nor its scope can be asked.
/// </summary>
internal sealed class CompiledDataSourcePolicies(CompiledTypes compiled, CodeCompilation compilation, ILogger<CompiledDataSourcePolicies> logger) : IDataSourcePolicy
{
    private bool logged;

    public ValueTask<bool> IsAllowedAsync(DataSourceRequest request, CancellationToken ct)
    {
        // Asking for the classes waits for the startup compilation, which decides both answers below.
        var policies = compiled.Create<IDataSourcePolicy>();
        if (!compiled.LeftOut<IDataSourcePolicy>() && compilation.UncompiledPolicy(typeof(IDataSourcePolicy)) is null) return policies.AllowAsync(request, ct);
        if (!logged)
        {
            logged = true;
            logger.LogError("{Action} on the data source {DataSource} was refused, because an access policy in the C# folder cannot run.", request.Action, request.DataSource);
        }
        return ValueTask.FromResult(false);
    }
}
