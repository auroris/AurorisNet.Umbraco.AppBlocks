using AurorisNet.AppBlocks.Connections;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>Registers connections with AppBlocks as a site does, for tests of the engine without a site.</summary>
public static class TestConnections
{
    public static IServiceCollection AddTestConnections(this IServiceCollection services, Action<AppBlocksBuilder> configure)
    {
        var builder = new AppBlocksBuilder();
        configure(builder);
        services.TryAddSingleton<TestEnvironment>();
        services.TryAddSingleton<IWebHostEnvironment>(sp => sp.GetRequiredService<TestEnvironment>());
        services.AddSingleton(sp => new ConnectionCatalog(sp.GetRequiredService<IConfiguration>(), sp.GetRequiredService<TestEnvironment>(), new EphemeralDataProtectionProvider(), builder.ConnectionRegistry, sp));
        services.AddSingleton<IApplicationConnectionFactory>(sp => Create(sp, builder.ConnectionRegistry, sp.GetRequiredService<ConnectionCatalog>()));
        return services;
    }

    public static IApplicationConnectionFactory Create(IServiceProvider services, ConnectionRegistry registry, ConnectionCatalog catalog) =>
        new ApplicationConnections(services, registry, catalog);

    private sealed class TestEnvironment : IWebHostEnvironment, IDisposable
    {
        private readonly string root = SiteDiagnostics.CreateTempSubdirectory("connections-").FullName;
        public TestEnvironment() => ContentRootPath = root;
        public void Dispose()
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
        public string ApplicationName { get; set; } = System.Reflection.Assembly.GetEntryAssembly()!.GetName().Name!;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = "";
        public string EnvironmentName { get; set; } = "Test";
        public string ContentRootPath { get; set; }
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
