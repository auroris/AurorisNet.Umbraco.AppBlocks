using AurorisNet.AppBlocks.Databases;
using AurorisNet.AppBlocks.Forms;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace AurorisNet.AppBlocks.Tests;

public sealed class ContractRegressionTests
{
    [Fact]
    public void Decoration_replaces_the_last_unkeyed_registration_in_place()
    {
        var services = new ServiceCollection();
        var repeated = ServiceDescriptor.Singleton(typeof(string), "last");
        services.AddSingleton("first");
        ((ICollection<ServiceDescriptor>)services).Add(repeated);
        ((ICollection<ServiceDescriptor>)services).Add(repeated);
        services.AddKeyedSingleton("key", "keyed");
        ServiceDecoration.Decorate<string>(services, (_, value) => $"wrapped {value}");
        using var provider = services.BuildServiceProvider();
        Assert.Equal(["first", "last", "wrapped last"], provider.GetServices<string>());
        Assert.Equal("keyed", provider.GetRequiredKeyedService<string>("key"));
    }

    private sealed class Provider(IFormResource resource) : IFormResourceProvider
    {
        public IEnumerable<IFormResource> Resources => [resource];
    }

    [Fact]
    public async Task A_non_SQL_form_class_resolves_by_key_from_a_provider_or_a_direct_registration()
    {
        var key = Guid.NewGuid();
        var resource = new SampleOrdersResource { ResourceKey = key };
        IFormResourceProvider provider = new Provider(resource);
        Assert.Same(resource, provider.FindByKey(key));
        foreach (var registry in new[] { new FormResourceRegistry([resource], []), new FormResourceRegistry([], [provider]) })
            Assert.Same(resource, await registry.FindAsync(key.ToString()));
    }

    [Fact]
    public async Task Duplicate_form_keys_are_reported_at_startup_and_lookup_keeps_the_first_form()
    {
        var key = Guid.NewGuid();
        var first = new SampleOrdersResource { Alias = "first", ResourceKey = key };
        var second = new SampleOrdersResource { Alias = "second", ResourceKey = key };
        var registry = new FormResourceRegistry([first, second], []);
        Assert.Same(first, await registry.FindAsync(key.ToString()));
        Assert.Same(second, registry.Find("second"));

        using var provider = new ServiceCollection().AddSingleton<IFormResource>(first).AddSingleton<IFormResource>(second).BuildServiceProvider();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new FormResourceValidation(provider.GetRequiredService<IServiceScopeFactory>()).StartAsync(default));
        Assert.Contains(key.ToString(), error.Message);
        Assert.Contains("'first' and 'second'", error.Message);
    }

    [Fact]
    public void Database_diagnostics_preserve_provider_context_and_remove_connection_credentials()
    {
        var unknown = Assert.Throws<InvalidOperationException>(() => Connections.DatabaseKinds.FromProvider("old-provider"));
        Assert.Contains("old-provider", unknown.Message);
        const string connection = "Server=example;User ID=editor;Password=\"part;two\"";
        var error = new InvalidOperationException($"Login failed for editor using {connection} (part;two).");
        var detail = DatabaseProviderError.Describe(error, connection);
        Assert.Contains("Login failed", detail);
        Assert.DoesNotContain("editor", detail);
        Assert.DoesNotContain("part;two", detail);
        Assert.DoesNotContain("Server=", detail);
        Assert.DoesNotContain("secret", DatabaseProviderError.Describe(new InvalidOperationException("Invalid Pwd=secret")));
    }

    [Theory]
    [InlineData(199)]
    [InlineData(302)]
    [InlineData(600)]
    public void Form_results_validate_status_on_construction_and_copy(int invalid)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new FormResult(invalid));
        var original = new FormResult(422);
        Assert.Throws<ArgumentOutOfRangeException>(() => original with { Status = invalid });
    }

    [Fact]
    public async Task Sql_for_another_dialect_refuses_before_creating_the_tracking_table()
    {
        var folder = Directory.CreateTempSubdirectory("appblocks-dialect-");
        try
        {
            var sql = folder.CreateSubdirectory("sqlserver");
            await File.WriteAllTextAsync(Path.Combine(sql.FullName, "001.sql"), "SELECT 1", TestContext.Current.CancellationToken);
            var schema = ApplicationSchema.FromDirectory(folder.FullName);
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            Assert.Throws<ApplicationSchemaException>(() => ApplicationDatabase.Ensure(connection, schema));
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table'";
            Assert.Equal(0L, cmd.ExecuteScalar());
            File.Delete(Path.Combine(sql.FullName, "001.sql"));
            ApplicationDatabase.Ensure(connection, ApplicationSchema.FromDirectory(folder.FullName));
        }
        finally { folder.Delete(true); }
    }
}
