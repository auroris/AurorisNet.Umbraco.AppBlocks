using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Umbraco.Cms.Api.Management.Controllers;
using Umbraco.Cms.Api.Management.Routing;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Web.Common.Authorization;

namespace AurorisNet.AppBlocks.Management;

/// <summary>The backoffice user groups, by key, alias and name, that the User Group Picker offers to an editor of content.</summary>
[ApiVersion("1.0")]
[VersionedApiBackOfficeRoute("appblocks")]
[ApiExplorerSettings(GroupName = "AppBlocks")]
[Authorize(Policy = AuthorizationPolicies.SectionAccessContent)]
public sealed class ReportUserGroupsController(IUserGroupService userGroups) : ManagementApiControllerBase
{
    [HttpGet("report-user-groups")]
    [HttpGet("user-groups")]
    public async Task<IActionResult> Groups()
    {
        Response.Headers.CacheControl = "no-store";
        return Ok((await userGroups.GetAllAsync(0, 1000)).Items.Select(g => new { key = g.Key, alias = g.Alias, name = g.Name })
            .OrderBy(g => g.name, StringComparer.OrdinalIgnoreCase));
    }
}
