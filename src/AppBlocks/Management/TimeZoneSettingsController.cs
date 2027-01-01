using AurorisNet.AppBlocks.Authentication;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Umbraco.Cms.Api.Management.Controllers;
using Umbraco.Cms.Api.Management.Routing;
using Umbraco.Cms.Web.Common.Authorization;

namespace AurorisNet.AppBlocks.Management;

/// <summary>The site's time zone as the Time zone screen shows it: the IANA id or null, and whether configuration sets it.</summary>
public sealed record TimeZoneSetting(string? TimeZone, bool Configured);

/// <summary>A new time zone for the screen to save: an IANA id, or null or empty text to clear it.</summary>
public sealed record SaveTimeZone(string? TimeZone);

/// <summary>Settings → AppBlocks → Time zone. Reading and saving both require <see cref="AppBlocksAuthorization.AdministratorPolicy"/>; saving also requires the Settings section.</summary>
[ApiVersion("1.0")]
[VersionedApiBackOfficeRoute("appblocks")]
[ApiExplorerSettings(GroupName = "AppBlocks")]
[Authorize(Policy = AppBlocksAuthorization.AdministratorPolicy)]
public sealed class TimeZoneSettingsController(SiteTimeZoneStore store) : ManagementApiControllerBase
{
    private TimeZoneSetting Current() => new(store.SiteTimeZone?.Id, store.IsConfigured);

    [HttpGet("time-zone")]
    public IActionResult Get()
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(Current());
    }

    [HttpPost("time-zone")]
    [Authorize(Policy = AuthorizationPolicies.SectionAccessSettings)]
    public async Task<IActionResult> Save(SaveTimeZone request, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        try { await store.SaveAsync(request.TimeZone, ct); }
        catch (ArgumentException error) { return Problem(error.Message, statusCode: 422); }
        await BackOfficeAudit.RecordAsync(HttpContext, Umbraco.Cms.Core.Models.AuditType.Save, "AppBlocks settings",
            Current().TimeZone is { } zone ? $"Set the site's time zone to {zone}" : "Cleared the site's time zone");
        return Ok(Current());
    }
}
