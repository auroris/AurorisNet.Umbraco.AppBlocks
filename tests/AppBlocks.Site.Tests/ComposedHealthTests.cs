using System.Net;
using AurorisNet.AppBlocks.Databases;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core.HealthChecks;

namespace AurorisNet.AppBlocks.Tests;

[Collection("Standalone Umbraco")]
[Trait("Category", "Site")]
public sealed class ComposedHealthTests
{
    [Fact]
    public async Task Umbraco_discovers_the_AppBlocks_health_check_and_inspects_the_installed_site()
    {
        await using var site = await BlockSite.StartAsync();
        using var scope = site.CreateScope();
        var checks = scope.ServiceProvider.GetRequiredService<HealthCheckCollection>();
        var check = Assert.Single(checks.OfType<AppBlocksHealthCheck>());
        var statuses = (await check.GetStatusAsync()).ToArray();
        // The check encodes each line as HTML for Umbraco's health dashboard.
        foreach (var section in new[] { "Connections", "Definitions", "Published data sources", "Anti-spam", "Procedures & C#" })
        {
            var status = Assert.Single(statuses, item => item.Message?.StartsWith(WebUtility.HtmlEncode(section) + ":") == true);
            Assert.NotEqual(StatusResultType.Error, status.ResultType);
        }
    }

    [Fact]
    public async Task Administrators_can_open_the_settings_screens_and_editors_can_use_the_picker_lists()
    {
        await using var site = await BlockSite.StartAsync();
        using var administrator = await site.SignInAsAdministratorAsync();
        var user = await site.CreateUserAsync("settings.editor", "settings.editor@example.invalid", "Settings editor");
        const string password = "Local-test-only-Editor91!";
        await site.SetPasswordAsync(user, password);
        using var editor = await site.SignInManagementApiAsync(user.Username, password);
        // The administrator policy guards the Settings screens' own data too; the pickers' lists stay open to every backoffice user.
        foreach (var screen in new[] { "appblocks/database-setup", "appblocks/definitions", "appblocks/forms", "appblocks/anti-spam" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await editor.GetAsync($"{site.PathBase}/umbraco/management/api/v1/{screen}")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await administrator.GetAsync($"{site.PathBase}/umbraco/management/api/v1/{screen}")).StatusCode);
        }
        Assert.Equal(HttpStatusCode.OK, (await editor.GetAsync($"{site.PathBase}/umbraco/management/api/v1/appblocks/connections")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await editor.GetAsync($"{site.PathBase}/umbraco/management/api/v1/appblocks/database-kinds")).StatusCode);
    }
}
