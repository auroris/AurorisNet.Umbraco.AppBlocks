using System.Net;
using AurorisNet.AppBlocks.Authentication;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Setup;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core.Configuration.Models;
using Umbraco.Cms.Core.HealthChecks;
using Umbraco.Cms.Core.Sync;

namespace AurorisNet.AppBlocks.Databases;

/// <summary>
/// Collects the read-only diagnostics used by the AppBlocks Settings screens. A contributor that implements
/// <see cref="IAppBlocksHealthReporter"/> may offer actions; one runs only for a User who passes
/// <see cref="AppBlocksAuthorization.AdministratorPolicy"/>, which is narrower than Umbraco's own access to the Health Check screen.
/// </summary>
[HealthCheck("33156cf5-dcf4-4275-867f-41cc59eddaa3", "Application blocks", Group = "AppBlocks")]
public sealed class AppBlocksHealthCheck(IServiceScopeFactory scopes) : HealthCheck
{
    internal const string MigrationSetting = "Umbraco:CMS:PackageMigration:RunSchemaAndContentMigrations";

    public override async Task<IEnumerable<HealthCheckStatus>> GetStatusAsync()
    {
        using var scope = scopes.CreateScope();
        var results = new List<HealthCheckStatus>();
        var services = scope.ServiceProvider;
        async Task Inspect(string label, Func<Task<IEnumerable<string>>> inspect, StatusResultType whenProblems = StatusResultType.Warning)
        {
            try
            {
                var problems = (await inspect()).ToArray();
                results.Add(new HealthCheckStatus(WebUtility.HtmlEncode(problems.Length == 0 ? $"{label}: ready." : $"{label}: {string.Join(" ", problems)}")) {
                    ResultType = problems.Length == 0 ? StatusResultType.Success : whenProblems,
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
            var problems = new List<string>();
            if (status.Packages.Any(p => p.Installed < p.Declared)) problems.Add("Some AppBlocks definitions are not installed.");
            problems.AddRange(status.Packages.Where(p => p.Changed.Count != 0 || p.Unrecorded != 0 || p.Installed != p.Declared)
                .Select(p => $"{p.Name}: {p.Installed}/{p.Declared} installed, {p.Changed.Count} changed, {p.Unrecorded} unrecorded."));
            // The installer does nothing on startup while Umbraco's package migrations are off, and would otherwise say nothing about it.
            if (problems.Count != 0 && services.GetService<IOptions<PackageMigrationSettings>>()?.Value.RunSchemaAndContentMigrations == false)
                problems.Add($"{MigrationSetting} is false, so AppBlocks does not install or repair its definitions when the site starts. "
                    + "Set it to true and restart the site, or install them with Reinstall definitions in Settings → AppBlocks → Definitions.");
            return problems;
        });
        await Inspect("Published data sources", async () =>
        {
            var catalog = services.GetRequiredService<DataSourceCatalog>();
            await catalog.LoadAsync();
            return catalog.DataSources.Where(source => source.Problem is not null).Select(source => $"{source.Alias}: {source.Problem}");
        });
        AddServers(services, results);
        await Inspect("Data folder", () => Task.FromResult(AppBlocksDataFolder.Problems(
            services.GetRequiredService<IConfiguration>(), services.GetRequiredService<IWebHostEnvironment>())), StatusResultType.Error);
        foreach (var contributor in services.GetServices<IAppBlocksHealthContributor>().OrderBy(item => item.Label, StringComparer.Ordinal))
        {
            if (contributor is IAppBlocksHealthReporter reporter) await Report(reporter, results);
            else await Inspect(contributor.Label, () => contributor.ProblemsAsync(CancellationToken.None));
        }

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

    /// <summary>Runs an action a contributor offered, for an AppBlocks administrator only. It never throws: a failure is the status it returns.</summary>
    public override async Task<HealthCheckStatus> ExecuteActionAsync(HealthCheckAction action)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var separator = action.Alias?.IndexOf('/') ?? -1;
            var owner = separator < 0 ? null : action.Alias![..separator];
            var reporter = owner is null ? null : services.GetServices<IAppBlocksHealthContributor>().OfType<IAppBlocksHealthReporter>()
                .FirstOrDefault(item => item.GetType().FullName == owner);
            if (reporter is null)
                return new HealthCheckStatus("This action is no longer offered. Run the check again.") { ResultType = StatusResultType.Error };
            if (!await IsAdministratorAsync(services))
                return new HealthCheckStatus(WebUtility.HtmlEncode($"{reporter.Label}: only an AppBlocks administrator can run this action. "
                    + "Ask a member of the Administrators group, or of a group named in AppBlocks:AdministratorGroups, to run it.")) { ResultType = StatusResultType.Error };
            var line = await reporter.ExecuteActionAsync(action.Alias![(separator + 1)..], CancellationToken.None);
            return new HealthCheckStatus(WebUtility.HtmlEncode($"{reporter.Label}: {line.Message}")) {
                ResultType = line.Severity switch {
                    AppBlocksHealthSeverity.Information => StatusResultType.Success,
                    AppBlocksHealthSeverity.Warning => StatusResultType.Warning,
                    _ => StatusResultType.Error,
                },
            };
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return new HealthCheckStatus(WebUtility.HtmlEncode($"The action failed: {DatabaseProviderError.Describe(error)}")) { ResultType = StatusResultType.Error };
        }
    }

    public override HealthCheckStatus ExecuteAction(HealthCheckAction action) => ExecuteActionAsync(action).GetAwaiter().GetResult();

    /// <summary>The alias Umbraco sends back for one of a contributor's actions: the contributor's type, then its own alias.</summary>
    internal static string ActionAlias(IAppBlocksHealthReporter reporter, string alias) => $"{reporter.GetType().FullName}/{alias}";

    private async Task Report(IAppBlocksHealthReporter reporter, List<HealthCheckStatus> results)
    {
        try
        {
            var lines = await reporter.ReportAsync(CancellationToken.None);
            if (lines.Count == 0)
                results.Add(new HealthCheckStatus(WebUtility.HtmlEncode($"{reporter.Label}: ready.")) { ResultType = StatusResultType.Success });
            foreach (var line in lines)
            {
                var status = new HealthCheckStatus(WebUtility.HtmlEncode($"{reporter.Label}: {line.Message}")) {
                    ResultType = line.Severity switch {
                        AppBlocksHealthSeverity.Information => StatusResultType.Info,
                        AppBlocksHealthSeverity.Warning => StatusResultType.Warning,
                        _ => StatusResultType.Error,
                    },
                };
                if (line.Actions.Count != 0)
                    status.Actions = line.Actions.Select(item => new HealthCheckAction(ActionAlias(reporter, item.Alias), Id) {
                        Name = item.Name,
                        Description = item.Description,
                    }).ToList();
                results.Add(status);
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            results.Add(new HealthCheckStatus(WebUtility.HtmlEncode($"{reporter.Label}: {DatabaseProviderError.Describe(error)}")) { ResultType = StatusResultType.Error });
        }
    }

    private static void AddServers(IServiceProvider services, List<HealthCheckStatus> results)
    {
        var role = AppBlocksServers.Role(services);
        results.Add(AppBlocksServers.Warning(role) is { } warning
            ? new HealthCheckStatus(WebUtility.HtmlEncode($"Servers: {warning}")) { ResultType = StatusResultType.Warning }
            : role == ServerRole.Unknown
                ? new HealthCheckStatus(WebUtility.HtmlEncode("Servers: Umbraco has not decided this server's role yet. Run the check again in a minute.")) { ResultType = StatusResultType.Info }
                : new HealthCheckStatus("Servers: ready.") { ResultType = StatusResultType.Success });
    }

    /// <summary>The same authority the AppBlocks management endpoints require, checked against the User of the current backoffice request.</summary>
    private static async Task<bool> IsAdministratorAsync(IServiceProvider services)
    {
        var user = services.GetService<Microsoft.AspNetCore.Http.IHttpContextAccessor>()?.HttpContext?.User;
        var authorization = services.GetService<IAuthorizationService>();
        if (user is null || authorization is null) return false;
        return (await authorization.AuthorizeAsync(user, AppBlocksAuthorization.AdministratorPolicy)).Succeeded;
    }
}
