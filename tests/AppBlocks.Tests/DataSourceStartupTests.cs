using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Databases;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Notifications;

namespace AurorisNet.AppBlocks.Tests;

[Collection("Standalone Umbraco")]
public sealed class DataSourceStartupTests(ITestOutputHelper output)
{
    [Fact]
    public async Task A_table_installed_by_an_Umbraco_startup_handler_is_available_on_its_next_form_lookup()
    {
        var installed = new TaskCompletionSource<(bool HostStarted, bool MissingBefore, bool AvailableAfter)>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var site = await BlockSite.BootAsync(configure: builder => {
            builder.Services.Replace(ServiceDescriptor.Singleton(services => ActivatorUtilities.CreateInstance<DataSourceRuntime>(services, new StartupClock())));
            builder.Services.AddSingleton(installed);
            builder.Services.AddTransient<INotificationAsyncHandler<UmbracoApplicationStartedNotification>, InstallTable>();
        });
        var result = await installed.Task.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        output.WriteLine($"Host ApplicationStarted had fired at the Umbraco startup lookup: {result.HostStarted}");
        Assert.True(result.MissingBefore);
        Assert.True(result.AvailableAfter);
    }

    // Even a slow first install must retry because the schema changed, independently of the five-second expiry.
    private sealed class StartupClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;
    }

    private sealed class InstallTable(DataSourceRuntime runtime, IApplicationConnectionFactory connections, IHostApplicationLifetime lifetime,
        TaskCompletionSource<(bool HostStarted, bool MissingBefore, bool AvailableAfter)> installed)
        : INotificationAsyncHandler<UmbracoApplicationStartedNotification>
    {
        public async Task HandleAsync(UmbracoApplicationStartedNotification notification, CancellationToken ct)
        {
            try
            {
                var source = new DataSourceDefinition {
                    Key = Guid.NewGuid(), Alias = "startup", Name = "Startup", Connection = ConnectionCatalog.ApplicationConnection,
                    Source = "STARTUP_TASKS", Access = DataSourceAccess.NotPublic,
                };
                var started = lifetime.ApplicationStarted.IsCancellationRequested;
                var missing = runtime.Plan(source).Plan is null;
                await using var connection = connections.CreateConnection(source.Connection);
                await connection.OpenAsync(ct);
                var root = SiteDiagnostics.CreateTempSubdirectory("startup-tables-");
                var scripts = root.CreateSubdirectory("sqlite");
                await File.WriteAllTextAsync(Path.Combine(scripts.FullName, "001-table.sql"), "CREATE TABLE STARTUP_TASKS (id INTEGER PRIMARY KEY, title TEXT)", ct);
                await ApplicationDatabase.EnsureAsync(connection, ApplicationSchema.FromDirectory(root.FullName), ct);
                installed.TrySetResult((started, missing, runtime.Plan(source).Plan is not null));
            }
            catch (Exception error) { installed.TrySetException(error); throw; }
        }
    }
}
