using AurorisNet.AppBlocks.Databases;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core.HealthChecks;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>
/// A site with Umbraco's package schema migrations turned off never gets AppBlocks' definitions on startup. The health check says
/// they are missing, names the setting, and gives the two ways to install them.
/// </summary>
[Collection("Standalone Umbraco")]
public sealed class DefinitionsHealthTests
{
    [Fact]
    public async Task A_site_with_package_migrations_off_is_told_its_definitions_are_missing_and_how_to_install_them()
    {
        await using var site = await BlockSite.BootAsync(configure: builder =>
            builder.Configuration[AppBlocksHealthCheck.MigrationSetting] = "false");
        using var scope = site.CreateScope();
        var check = Assert.Single(scope.ServiceProvider.GetRequiredService<HealthCheckCollection>().OfType<AppBlocksHealthCheck>());
        var statuses = (await check.GetStatusAsync()).ToArray();

        var definitions = Assert.Single(statuses, status => status.Message.StartsWith("Definitions:", StringComparison.Ordinal));
        Assert.Equal(StatusResultType.Warning, definitions.ResultType);
        Assert.Contains("not installed", definitions.Message);
        Assert.Contains("Umbraco:CMS:PackageMigration:RunSchemaAndContentMigrations is false", definitions.Message);
        Assert.Contains("Reinstall definitions in Settings → AppBlocks → Definitions", definitions.Message);
        // The test site runs on one server, and its data folder is writable.
        Assert.Equal(StatusResultType.Success, Assert.Single(statuses, status => status.Message.StartsWith("Servers:", StringComparison.Ordinal)).ResultType);
        Assert.Equal(StatusResultType.Success, Assert.Single(statuses, status => status.Message.StartsWith("Data folder:", StringComparison.Ordinal)).ResultType);
    }
}
