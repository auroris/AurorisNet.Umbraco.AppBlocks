using Asp.Versioning;
using AurorisNet.AppBlocks.Authentication;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Management;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Umbraco.Cms.Api.Management.Controllers;
using Umbraco.Cms.Api.Management.Routing;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Security;

namespace AurorisNet.AppBlocks.SqlWorkspace;

/// <summary>Runs the SQL an AppBlocks administrator types, on any connection of the site.</summary>
[ApiVersion("1.0")]
[VersionedApiBackOfficeRoute("appblocks/sql")]
[ApiExplorerSettings(GroupName = "AppBlocks")]
[Authorize(Policy = AppBlocksAuthorization.AdministratorPolicy)]
public sealed class SqlWorkspaceController(IBackOfficeSecurityAccessor security) : ManagementApiControllerBase
{
    /// <summary>Runs the selected statements, or the one at the cursor. An error from the database is part of the answer, beside what ran before it.</summary>
    [HttpPost("run")]
    public async Task<IActionResult> Run(SqlRunRequest request, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        if (security.BackOfficeSecurity?.CurrentUser is not { } user) return Forbid();
        var actor = new DataSourceUser("backoffice:" + user.Key, null, user.Username, user.Email,
            user.Groups.Select(group => group.Name ?? group.Alias).ToArray(), IsBackOfficeUser: true) {
            UserGroupAliases = user.Groups.Select(group => group.Alias).ToArray(),
        };
        var result = await HttpContext.RequestServices.GetRequiredService<SqlRunner>().RunAsync(request, actor, ct);
        if (!result.RolledBack && result.Outcomes.Any(outcome => !outcome.OnlyReads))
            await BackOfficeAudit.RecordAsync(HttpContext, AuditType.Custom, "AppBlocks SQL", $"Ran SQL on the connection \"{request.Connection}\"");
        return Ok(result);
    }

    /// <summary>Stops a run in progress. Its own request then answers with what had finished.</summary>
    [HttpPost("cancel/{id:guid}")]
    public IActionResult Cancel(Guid id) => HttpContext.RequestServices.GetRequiredService<SqlRuns>().Cancel(id) ? Ok() : NotFound();
}
