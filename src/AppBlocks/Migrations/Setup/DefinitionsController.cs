using AurorisNet.AppBlocks.Setup;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Umbraco.Cms.Api.Management.Controllers;
using Umbraco.Cms.Api.Management.Routing;
using AurorisNet.AppBlocks.Authentication;
using Umbraco.Cms.Web.Common.Authorization;

namespace AurorisNet.AppBlocks.Management;

/// <summary>The definitions each package installs in Umbraco: where they stand, and the reset and removal an administrator can ask for.</summary>
[ApiVersion("1.0")]
[VersionedApiBackOfficeRoute("appblocks")]
[ApiExplorerSettings(GroupName = "AppBlocks")]
[Authorize(Policy = AppBlocksAuthorization.AdministratorPolicy)]
public sealed class DefinitionsController(SchemaInstaller installer, BlockGridAllowances allowances) : ManagementApiControllerBase
{
    [HttpGet("definitions")]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await installer.StatusAsync(ct));
    }

    [HttpPost("definitions/reinstall")]
    [Authorize(Policy = AuthorizationPolicies.SectionAccessSettings)]
    public async Task<IActionResult> Reinstall(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            var change = await installer.ReinstallAsync(ct);
            await allowances.ApplyAsync(ct);
            await Management.BackOfficeAudit.RecordAsync(HttpContext, Umbraco.Cms.Core.Models.AuditType.Custom, "AppBlocks definitions",
                $"Reinstalled the AppBlocks definitions: {change.Created} created, {change.Updated} reset");
            return Ok(change);
        }
        catch (InvalidOperationException error) { return Problem(error.Message, statusCode: 422); }
    }

    [HttpPost("definitions/uninstall")]
    [Authorize(Policy = AuthorizationPolicies.SectionAccessSettings)]
    public async Task<IActionResult> Uninstall(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            var change = await installer.UninstallAsync(ct);
            await Management.BackOfficeAudit.RecordAsync(HttpContext, Umbraco.Cms.Core.Models.AuditType.Delete, "AppBlocks definitions",
                $"Uninstalled the AppBlocks definitions: {change.Deleted} deleted");
            return Ok(change);
        }
        catch (InvalidOperationException error) { return Problem(error.Message, statusCode: 422); }
    }
}
