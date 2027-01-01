using Asp.Versioning;
using AurorisNet.AppBlocks.Authentication;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Management;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Umbraco.Cms.Api.Management.Controllers;
using Umbraco.Cms.Api.Management.Routing;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.SqlWorkspace;

/// <summary>Runs the SQL an AppBlocks administrator types or draws, on any connection of the site.</summary>
[ApiVersion("1.0")]
[VersionedApiBackOfficeRoute("appblocks/sql")]
[ApiExplorerSettings(GroupName = "AppBlocks")]
[Authorize(Policy = AppBlocksAuthorization.AdministratorPolicy)]
public sealed class SqlWorkspaceController(IBackOfficeSecurityAccessor security) : ManagementApiControllerBase
{
    /// <summary>The tables and views a connection finds, with their primary keys and the foreign keys between them.</summary>
    [HttpGet("catalog")]
    public Task<IActionResult> Catalog(string connection, CancellationToken ct) => ReadAsync(connection, async catalog => await catalog.ReadAsync(connection, ct));

    /// <summary>The columns of each table, named as a statement names it. Null stands for one the connection does not find.</summary>
    [HttpGet("columns")]
    public Task<IActionResult> Columns(string connection, [FromQuery] string[] table, CancellationToken ct) => ReadAsync(connection, async catalog => await catalog.ColumnsAsync(connection, table, ct));

    /// <summary>What keeps a query from being the row source of a data source: an empty list when nothing does.</summary>
    [HttpPost("check")]
    public Task<IActionResult> Check(SqlCheckRequest request) => ReadAsync(request.Connection, _ =>
        Task.FromResult<object>(SqlRunner.RowSourceErrors(request.Sql, HttpContext.RequestServices.GetRequiredService<IApplicationConnectionFactory>().Dialect(request.Connection))));

    /// <summary>The content items a SQL data source can be created under, with the names that lead to each.</summary>
    [HttpGet("folders")]
    public IActionResult Folders()
    {
        Response.Headers.CacheControl = "no-store";
        var services = HttpContext.RequestServices;
        var content = services.GetRequiredService<IContentService>();
        var types = services.GetRequiredService<IContentTypeService>().GetAll()
            .Where(type => type.AllowedContentTypes?.Any(allowed => allowed.Alias == DataSourceSchema.SqlAlias) == true).Select(type => type.Id).ToArray();
        var folders = types.Length == 0 ? [] : content.GetPagedOfTypes(types, 0, 500, out _, null, Ordering.By("path")).Where(item => !item.Trashed);
        return Ok(folders.Select(item => new { id = item.Key, name = string.Join(" / ", content.GetAncestors(item).OrderBy(above => above.Level).Append(item).Select(part => part.Name)) }));
    }

    private async Task<IActionResult> ReadAsync(string connection, Func<SqlCatalog, Task<object>> read)
    {
        Response.Headers.CacheControl = "no-store";
        var services = HttpContext.RequestServices;
        try { return Ok(await read(services.GetRequiredService<SqlCatalog>())); }
        catch (Exception error) when (error is not OperationCanceledException)
        { return Problem(services.GetRequiredService<SqlRunner>().Describe(error, connection), statusCode: 422); }
    }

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
