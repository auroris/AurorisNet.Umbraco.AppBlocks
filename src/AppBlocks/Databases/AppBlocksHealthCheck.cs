using System.Net;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Setup;
using Umbraco.Cms.Core.HealthChecks;

namespace AurorisNet.AppBlocks.Databases;

/// <summary>Collects the read-only diagnostics used by the AppBlocks Settings screens.</summary>
[HealthCheck("33156cf5-dcf4-4275-867f-41cc59eddaa3", "Application blocks", Group = "AppBlocks")]
public sealed class AppBlocksHealthCheck(IServiceScopeFactory scopes) : HealthCheck
{
    public override async Task<IEnumerable<HealthCheckStatus>> GetStatusAsync()
    {
        using var scope = scopes.CreateScope();
        var results = new List<HealthCheckStatus>();
        var services = scope.ServiceProvider;
        async Task Inspect(string label, Func<Task<IEnumerable<string>>> inspect)
        {
            try
            {
                var problems = (await inspect()).ToArray();
                results.Add(new HealthCheckStatus(WebUtility.HtmlEncode(problems.Length == 0 ? $"{label}: ready." : $"{label}: {string.Join(" ", problems)}")) {
                    ResultType = problems.Length == 0 ? StatusResultType.Success : StatusResultType.Warning,
                });
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                results.Add(new HealthCheckStatus(WebUtility.HtmlEncode($"{label}: {DatabaseProviderError.Describe(error)}")) { ResultType = StatusResultType.Error });
            }
        }

        await Inspect("Connections", () => Task.FromResult(services.GetRequiredService<ConnectionCatalog>().List()
            .Where(c => c.Problem is not null).Select(c => $"{c.Name}: {c.Problem}")));
        await Inspect("Definitions", async () =>
        {
            var status = await services.GetRequiredService<SchemaInstaller>().StatusAsync(CancellationToken.None);
            if (status.Uninstalled) return new[] { "Definitions are uninstalled." };
            return status.Packages.Where(p => p.Changed.Count != 0 || p.Unrecorded != 0 || p.Installed != p.Declared)
                .Select(p => $"{p.Name}: {p.Installed}/{p.Declared} installed, {p.Changed.Count} changed, {p.Unrecorded} unrecorded.");
        });
        await Inspect("Published data sources", async () =>
        {
            var catalog = services.GetRequiredService<DataSourceCatalog>();
            await catalog.LoadAsync();
            return catalog.DataSources.Where(source => source.Problem is not null).Select(source => $"{source.Alias}: {source.Problem}");
        });
        foreach (var contributor in services.GetServices<IAppBlocksHealthContributor>().OrderBy(item => item.Label, StringComparer.Ordinal))
            await Inspect(contributor.Label, () => contributor.ProblemsAsync(CancellationToken.None));

        foreach (var feature in services.GetServices<IDatabaseSetupFeature>())
        {
            try
            {
                var status = await feature.StatusAsync(CancellationToken.None);
                results.Add(new HealthCheckStatus(WebUtility.HtmlEncode($"{status.Title}: {status.Summary}")) {
                    ResultType = status.State switch {
                        DatabaseFeatureState.Ready => StatusResultType.Success,
                        DatabaseFeatureState.Automatic or DatabaseFeatureState.SiteManaged => StatusResultType.Info,
                        DatabaseFeatureState.Unreachable => StatusResultType.Error,
                        _ => StatusResultType.Warning,
                    },
                });
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                results.Add(new HealthCheckStatus(WebUtility.HtmlEncode($"{feature.Alias}: {DatabaseProviderError.Describe(error)}")) { ResultType = StatusResultType.Error });
            }
        }
        return results;
    }
}
