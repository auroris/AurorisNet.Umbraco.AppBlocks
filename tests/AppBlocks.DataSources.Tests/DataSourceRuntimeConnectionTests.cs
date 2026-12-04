using AurorisNet.AppBlocks.Connections;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using AurorisNet.AppBlocks.DataSources;

namespace AurorisNet.AppBlocks.Tests;

public sealed class DataSourceRuntimeConnectionTests
{
    [Fact]
    public async Task Forms_can_inspect_and_query_a_database_without_the_reports_companion()
    {
        var root = SiteDiagnostics.CreateTempSubdirectory("appblocks-core-").FullName;
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["ConnectionStrings:umbracoDbDSN"] = "Data Source=" + Path.Combine(root, "cms.db"),
            ["ConnectionStrings:umbracoDbDSN_ProviderName"] = "Microsoft.Data.Sqlite",
        }).Build();
        var catalog = new ConnectionCatalog(config, new Environment(root), new EphemeralDataProtectionProvider());
        using var services = new ServiceCollection().BuildServiceProvider();
        var builder = new ConnectionRegistry().AddConnection("Business", _ => new SqliteConnection("Data Source=" + Path.Combine(root, "business.db")));
        var connections = TestConnections.Create(services, builder, catalog);
        Assert.Equal(DatabaseDialect.Sqlite, connections.Dialect("UmbracoDb"));
        Assert.Equal(DatabaseDialect.Sqlite, connections.Dialect("Business"));
        await using (var connection = connections.CreateConnection(ConnectionCatalog.ApplicationConnection)) {
            await connection.OpenAsync();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE Tasks (id INTEGER PRIMARY KEY, title TEXT NOT NULL); INSERT INTO Tasks VALUES (1, 'Base forms work');";
            await command.ExecuteNonQueryAsync();
        }
        var runtime = new DataSourceRuntime(connections, NullLogger<DataSourceRuntime>.Instance, managed: catalog);
        var errors = new List<string>();
        var values = new Dictionary<string, object?> { ["alias"] = "tasks", ["access"] = "Public", ["source"] = "Tasks", ["keyColumns"] = "id" };
        var definition = DataSourceDefinition.Read(Guid.NewGuid(), "Tasks", key => values.GetValueOrDefault(key), _ => [], errors)!;
        Assert.Empty(errors);
        Assert.Equal(ConnectionCatalog.ApplicationConnection, definition.Connection);
        Assert.Empty(runtime.Validate(definition));
        Assert.Contains(runtime.Plan(definition).Plan!.Columns, c => c.Column == "title");
        await using var opened = await runtime.OpenAsync(definition.Connection, default);
        using var read = opened.CreateCommand();
        read.CommandText = "SELECT title FROM Tasks WHERE id = 1";
        Assert.Equal("Base forms work", await read.ExecuteScalarAsync());
        Assert.Equal(Path.Combine(root, ConnectionCatalog.ApplicationDatabaseFile), opened.DataSource);
        read.CommandText = "PRAGMA journal_mode";
        Assert.Equal("wal", await read.ExecuteScalarAsync());
        read.CommandText = "PRAGMA foreign_keys";
        Assert.Equal(1L, await read.ExecuteScalarAsync());
        Assert.False(File.Exists(Path.Combine(root, "cms.db")));
        Assert.Throws<AurorisNet.AppBlocks.Connections.ConnectionNotRegisteredException>(() => connections.CreateConnection("Missing"));
    }

    [Fact]
    public async Task A_data_source_on_an_unreadable_saved_connection_reports_the_reason()
    {
        var root = SiteDiagnostics.CreateTempSubdirectory("appblocks-unreadable-").FullName;
        try
        {
            var config = new ConfigurationBuilder().Build();
            var file = Path.Combine(root, "business.db");
            await new ConnectionCatalog(config, new Environment(root), new EphemeralDataProtectionProvider())
                .SaveAsync(new("Business", "sqlite", $"Data Source={file};Pooling=False"), default);

            // Another key ring, as after connections.json is copied to another server.
            var catalog = new ConnectionCatalog(config, new Environment(root), new EphemeralDataProtectionProvider());
            using var services = new ServiceCollection().BuildServiceProvider();
            var connections = TestConnections.Create(services, new ConnectionRegistry(), catalog);
            // A data source on it reports the reason rather than failing the request.
            var runtime = new DataSourceRuntime(connections, NullLogger<DataSourceRuntime>.Instance, managed: catalog);
            var errors = new List<string>();
            var values = new Dictionary<string, object?> { ["alias"] = "tasks", ["access"] = "Public", ["source"] = "Tasks", ["keyColumns"] = "id", ["connection"] = "Business" };
            var definition = DataSourceDefinition.Read(Guid.NewGuid(), "Tasks", key => values.GetValueOrDefault(key), _ => [], errors)!;
            Assert.Contains(runtime.Validate(definition), error => error.Contains("cannot be read"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private sealed class Environment(string root) : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = typeof(DataSourceRuntimeConnectionTests).Assembly.GetName().Name!;
        public string EnvironmentName { get; set; } = "Development";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = root;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }
}
