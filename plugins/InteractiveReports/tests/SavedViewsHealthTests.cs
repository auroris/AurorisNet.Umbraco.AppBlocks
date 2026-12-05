using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.Databases;
using AurorisNet.AppBlocks.InteractiveReports.Connections;
using AurorisNet.AppBlocks.InteractiveReports.Reports;
using InteractiveReport.AspNetCore;
using InteractiveReport.Core.Authorization;
using InteractiveReport.Core.Execution;
using InteractiveReport.Core.SavedReports;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core.HealthChecks;

namespace AurorisNet.AppBlocks.InteractiveReports.Tests;

/// <summary>
/// The saved-views connection on the Application blocks health check. The saved-view tables' Database setup line already reports a
/// connection that does not resolve, and the health check shows that line as an error, so Interactive Reports needs no contributor of its own.
/// </summary>
public sealed class SavedViewsHealthTests
{
    [Fact]
    public async Task A_saved_views_connection_that_names_no_connection_is_an_error_on_the_health_check()
    {
        var root = SiteDiagnostics.CreateTempSubdirectory("saved-views-health-").FullName;
        try
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
                ["AppBlocks:DataRoot"] = root,
                ["InteractiveReport:SavedReports:Connection"] = "NoSuchDb",
            }).Build();
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IConfiguration>(configuration);
            var environment = new Environment(root);
            services.AddSingleton<IWebHostEnvironment>(environment);
            var connections = new AppBlocksBuilder().AddConnection("ViewsDb", _ => new SqliteConnection($"Data Source={Path.Combine(root, "views.db")};Pooling=False"));
            services.AddInteractiveReports(configuration).AddConnectionsFrom(connections);
            await using var reports = services.BuildServiceProvider();
            var catalog = new ConnectionCatalog(configuration, environment, new EphemeralDataProtectionProvider(), connections.ConnectionRegistry, reports);
            var factory = new ManagedConnectionFactory(reports.GetRequiredService<IReportConnectionFactory>(), catalog);
            var store = new SavedViewStore(reports.GetRequiredService<ISavedReportStore>(), catalog, factory, reports.GetRequiredService<ILogger<SavedViewStore>>());
            var setup = new SavedViewsDatabaseSetup(store, reports.GetRequiredService<IAdministratorStore>(), catalog, factory, configuration,
                reports.GetRequiredService<IOptionsMonitor<InteractiveReportOptions>>());

            var status = await setup.StatusAsync(TestContext.Current.CancellationToken);
            Assert.Equal(DatabaseFeatureState.Unreachable, status.State);
            // A name nothing registers fails in the store's own configuration, and that summary names the settings section.
            Assert.Contains("InteractiveReport:SavedReports does not name a usable connection", status.Summary);

            await using var site = new ServiceCollection().AddSingleton<IDatabaseSetupFeature>(setup).BuildServiceProvider();
            var check = new AppBlocksHealthCheck(site.GetRequiredService<IServiceScopeFactory>());
            var line = Assert.Single(await check.GetStatusAsync(), item => item.Message.StartsWith("Saved report views:", StringComparison.Ordinal));
            Assert.Equal(StatusResultType.Error, line.ResultType);
            Assert.False(File.Exists(Path.Combine(root, "views.db")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private sealed class Environment(string root) : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "AppBlocks.InteractiveReports.Tests";
        public string EnvironmentName { get; set; } = "Development";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = root;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }
}
