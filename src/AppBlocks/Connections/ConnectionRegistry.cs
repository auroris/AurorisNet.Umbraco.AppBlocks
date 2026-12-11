using System.Data.Common;
using AurorisNet.AppBlocks.Databases;

namespace AurorisNet.AppBlocks.Connections;

/// <summary>Registers the application connections, declared dialects and schemas available to a site.</summary>
public sealed class ConnectionRegistry
{
    /// <summary>Registers the factory that opens a named connection through these registrations and the site's catalog.</summary>
    public static void AddApplicationConnectionFactory(IServiceCollection services)
        => services.AddSingleton<IApplicationConnectionFactory, ApplicationConnections>();

    internal Dictionary<string, Func<IServiceProvider, DbConnection>> Connections { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal Dictionary<string, (string Label, string FileName)> LocalDefaults { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal Dictionary<string, DatabaseDialect> Dialects { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The application databases, apart from their factories: a configured or saved connection string never runs its factory.</summary>
    internal Dictionary<string, ApplicationSchema> Schemas { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>What a name's factory makes for something only looking, where that differs from <see cref="Connections"/>: nothing on disk is prepared for it.</summary>
    internal Dictionary<string, Func<IServiceProvider, DbConnection>> LookOnlyConnections { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal event Action<string>? ConnectionAdded;
    public IEnumerable<string> ConnectionNames => Connections.Keys;

    /// <summary>Registers current connections with another engine and keeps it informed of later registrations.</summary>
    public void RegisterConnections(Action<string, Func<IServiceProvider, DbConnection>, DatabaseDialect?> register)
    {
        void Register(string name) => register(name, provider => CreateRegistered(name, provider),
            Dialects.TryGetValue(name, out var dialect) ? dialect : null);
        foreach (var name in ConnectionNames) Register(name);
        ConnectionAdded += Register;
    }

    internal HashSet<string> ReservedConnectionNames { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Keeps a connection name that a companion opens through its own factory, from being
    /// saved on the Connections screen, where a saved connection would take the name over.
    /// </summary>
    public ConnectionRegistry ReserveConnectionName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ReservedConnectionNames.Add(name);
        return this;
    }

    public ConnectionRegistry AddConnection(string name, Func<IServiceProvider, DbConnection> factory, DatabaseDialect? dialect = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(factory);
        Connections[name] = factory;
        LocalDefaults.Remove(name);
        LookOnlyConnections.Remove(name);
        Dialects.Remove(name);
        Schemas.Remove(name);
        if (dialect is { } declared) Dialects[name] = declared;
        ConnectionAdded?.Invoke(name);
        return this;
    }

    /// <summary>Offers a package-owned SQLite file beside the CMS database unless the site registers its own factory.
    /// An explicit connection string takes precedence. Inspecting the local default leaves the file untouched.</summary>
    public void TryAddLocalDatabase(string name, string label, string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        if (Connections.ContainsKey(name)) return;
        LocalDefaults.Add(name, (label, fileName));
        Connections.Add(name, provider => provider.GetRequiredService<ConnectionCatalog>().Openable(name));
        ConnectionAdded?.Invoke(name);
    }

    /// <summary>A connection to <paramref name="name"/> for use, which ensures the schema when it opens if the name is an application database.</summary>
    internal DbConnection Create(string name, Func<DbConnection> create, IServiceProvider provider)
        => Schemas.TryGetValue(name, out var schema) ? ApplicationDatabase.EnsureOnOpen(create(), create, name, schema, provider) : ApplicationDatabase.RegisterTimeZoneFunction(create());

    /// <summary>
    /// What a registered name opens, for callers that come to the registration first, such as the report engine asking an unopened
    /// connection for its dialect: what the catalog holds under the name wins, as it does everywhere else, and the factory makes the rest.
    /// </summary>
    internal DbConnection CreateRegistered(string name, IServiceProvider provider) => CreateConnection(name, provider.GetService<ConnectionCatalog>(), provider);

    /// <summary>
    /// The one route from a name to a connection for use, which <see cref="ConnectionCatalog.Openable"/> and
    /// <see cref="IApplicationConnectionFactory.CreateConnection"/> both take: what <paramref name="catalog"/> holds under the name, else its factory.
    /// </summary>
    /// <exception cref="ConnectionNotRegisteredException">Neither knows the name.</exception>
    internal DbConnection CreateConnection(string name, ConnectionCatalog? catalog, IServiceProvider provider)
        => catalog?.Find(name) is { } material ? Create(name, () => ConnectionCatalog.Create(material, applicationDatabase: LookOnlyConnections.ContainsKey(name)), provider)
            : Connections.TryGetValue(name, out var factory) ? Create(name, () => factory(provider), provider)
            : throw NotRegistered(name);

    internal static ConnectionNotRegisteredException NotRegistered(string name) => new($"The connection {name} is not registered with AppBlocks. Choose an available connection.");
}
