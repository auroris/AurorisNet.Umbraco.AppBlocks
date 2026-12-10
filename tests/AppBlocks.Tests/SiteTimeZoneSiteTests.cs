using System.Net;
using System.Net.Http.Json;
using AurorisNet.AppBlocks.Management;
using Microsoft.Extensions.Options;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>The optional site time zone on a real site: the Time zone screen's endpoints, and a configured zone checked at startup.</summary>
[Collection("Standalone Umbraco")]
public sealed class SiteTimeZoneSiteTests
{
    private const string Setting = "/umbraco/management/api/v1/appblocks/time-zone";

    [Fact]
    public async Task An_administrator_sets_and_clears_the_zone_and_a_visitor_cannot()
    {
        await using var site = await BlockSite.BootAsync();
        using var visitor = site.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.GetAsync(Setting)).StatusCode);
        using var admin = await site.SignInAsAdministratorAsync();
        Assert.Equal(new TimeZoneSetting(null, false), await admin.GetFromJsonAsync<TimeZoneSetting>(Setting));
        using (var refused = await admin.PostAsJsonAsync(Setting, new SaveTimeZone("Mountain Standard Time")))
            Assert.Equal((HttpStatusCode)422, refused.StatusCode);
        using (var saved = await admin.PostAsJsonAsync(Setting, new SaveTimeZone("America/Edmonton")))
            Assert.Equal(new TimeZoneSetting("America/Edmonton", false), await saved.Content.ReadFromJsonAsync<TimeZoneSetting>());
        using (var cleared = await admin.PostAsJsonAsync(Setting, new SaveTimeZone(null)))
            Assert.Equal(new TimeZoneSetting(null, false), await cleared.Content.ReadFromJsonAsync<TimeZoneSetting>());
    }

    [Fact]
    public async Task A_configured_zone_is_read_only_on_the_screen()
    {
        await using var site = await BlockSite.BootAsync(configure: builder => builder.Configuration["AppBlocks:TimeZone"] = "Europe/Paris");
        using var admin = await site.SignInAsAdministratorAsync();
        Assert.Equal(new TimeZoneSetting("Europe/Paris", true), await admin.GetFromJsonAsync<TimeZoneSetting>(Setting));
        using var refused = await admin.PostAsJsonAsync(Setting, new SaveTimeZone("Asia/Tokyo"));
        Assert.Equal((HttpStatusCode)422, refused.StatusCode);
    }

    [Fact]
    public async Task A_configured_zone_that_is_not_an_IANA_id_stops_the_start()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(() => BlockSite.BootAsync(configure: builder => builder.Configuration["AppBlocks:TimeZone"] = "Mountain Standard Time"));
        Assert.Contains("AppBlocks:TimeZone", (error as OptionsValidationException)?.Message ?? error.ToString());
    }
}
