using AurorisNet.AppBlocks.Connections;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;

namespace AurorisNet.AppBlocks.Tests;

public sealed class ConnectionCatalogTests
{
    private sealed class Environment(string root) : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = typeof(ConnectionCatalogTests).Assembly.GetName().Name!;
        public string EnvironmentName { get; set; } = "Development";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = Path.Combine(root, "wwwroot");
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }

    [Fact]
    public void Inspections_support_time_zone_conversion_without_a_schema()
    {
        var root = SiteDiagnostics.CreateTempSubdirectory("appblocks-time-zone-").FullName;
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:umbracoDbDSN"] = "Data Source=:memory:",
            ["ConnectionStrings:umbracoDbDSN_ProviderName"] = "Microsoft.Data.Sqlite",
        }).Build();
        var catalog = new ConnectionCatalog(config, new Environment(root), new EphemeralDataProtectionProvider());
        using var connection = catalog.Inspectable(ConnectionCatalog.UmbracoConnection);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT appblocks_at_time_zone('2025-12-01T00:00:00Z', ' UTC '), appblocks_at_time_zone('2025-12-01', NULL), appblocks_at_time_zone('2025-12-01', 'invalid/zone')";
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal("2025-12-01 00:00:00", reader.GetString(0));
        Assert.True(reader.IsDBNull(1));
        Assert.True(reader.IsDBNull(2));
    }

    [Fact]
    public async Task Connections_default_to_AppBlocks_and_round_trip_encrypted_changes_without_a_restart()
    {
        var root = SiteDiagnostics.CreateTempSubdirectory("appblocks-connections-").FullName;
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:umbracoDbDSN"] = "Data Source=" + Path.Combine(root, "cms.db"),
            ["ConnectionStrings:umbracoDbDSN_ProviderName"] = "Microsoft.Data.Sqlite",
        }).Build();
        var protection = new EphemeralDataProtectionProvider();
        var catalog = new ConnectionCatalog(config, new Environment(root), protection);
        var defaults = Assert.Single(catalog.List(), c => c.IsDefault);
        Assert.Equal(ConnectionCatalog.ApplicationConnection, defaults.Name);
        Assert.True(defaults.IsDefault); Assert.True(defaults.ReadOnly); Assert.Equal("sqlite", defaults.Provider);
        using (var connection = catalog.Openable("UmbracoDb")) Assert.Contains("cms.db", connection.ConnectionString);
        const string secret = "A-connection-secret-that-must-not-be-exported";
        await catalog.SaveAsync(new("Business", "sqlServer", "Server=localhost;User ID=app;Password=" + secret), default);
        Assert.DoesNotContain(secret, File.ReadAllText(Path.Combine(root, "App_Data", "AppBlocks", "connections.json")));
        Assert.DoesNotContain(secret, JsonSerializer.Serialize(catalog.List()));
        var reopened = new ConnectionCatalog(config, new Environment(root), protection);
        using (var connection = reopened.Openable("Business")) Assert.Contains(secret, connection.ConnectionString);
        var before = reopened.Revision("Business");
        await catalog.SaveAsync(new("Business", "sqlServer", "Server=another-server;User ID=app;Password=" + secret), default);
        Assert.NotEqual(before, reopened.Revision("Business"));
        using (var connection = reopened.Openable("Business")) Assert.Contains("another-server", connection.ConnectionString);
        await Assert.ThrowsAsync<ArgumentException>(() => catalog.SaveAsync(new("UmbracoDb", "sqlite", "Data Source=other.db"), default));
        await Assert.ThrowsAsync<ArgumentException>(() => catalog.SaveAsync(new("AttachmentsDb", "sqlite", "Data Source=other.db"), default));
        await Assert.ThrowsAsync<ArgumentException>(() => catalog.SaveAsync(new("AppBlocksDb", "sqlite", "Data Source=other.db"), default));
        await Assert.ThrowsAsync<ArgumentException>(() => catalog.SaveAsync(new("../escape", "sqlite", "Data Source=other.db"), default));
    }

    [Fact]
    public async Task Testing_a_missing_SQLite_file_does_not_create_it()
    {
        var root = SiteDiagnostics.CreateTempSubdirectory("appblocks-test-").FullName;
        var file = Path.Combine(root, "missing.db");
        var catalog = new ConnectionCatalog(new ConfigurationBuilder().Build(), new Environment(root), new EphemeralDataProtectionProvider());
        await Assert.ThrowsAsync<SqliteException>(() => catalog.TestAsync(new("Example", "sqlite", "Data Source=" + file), default));
        Assert.False(File.Exists(file));
        await Assert.ThrowsAsync<SqliteException>(() => catalog.TestAsync(new(ConnectionCatalog.ApplicationConnection, "sqlite", null), default));
        Assert.False(Directory.Exists(Path.Combine(root, "App_Data")));
    }

}
