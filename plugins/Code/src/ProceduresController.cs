using System.Security.Claims;
using System.Text.Json;
using Asp.Versioning;
using AurorisNet.AppBlocks.Authentication;
using AurorisNet.AppBlocks.Code;
using AurorisNet.AppBlocks.Databases;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Procedures;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Identity;
using Umbraco.Cms.Api.Management.Controllers;
using Umbraco.Cms.Api.Management.Routing;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Security;

namespace AurorisNet.AppBlocks.Management;

[ApiVersion("1.0")]
[VersionedApiBackOfficeRoute("appblocks/procedures")]
[ApiExplorerSettings(GroupName = "AppBlocks")]
[Authorize(Policy = AppBlocksAuthorization.AdministratorPolicy)]
public sealed class ProceduresController : ManagementApiControllerBase
{
    private T Service<T>() where T : notnull => HttpContext.RequestServices.GetRequiredService<T>();
    private ProcedureEditor Editor => Service<ProcedureEditor>();

    [HttpGet]
    public Task<IActionResult> State(CancellationToken ct) => Run(() => Editor.SnapshotAsync(ct));

    [HttpGet("source")]
    public Task<IActionResult> Source(string name, CancellationToken ct) => Run(() => Editor.SourceAsync(name, ct));

    [HttpGet("usages")]
    public Task<IActionResult> Usages(string name, CancellationToken ct)
        => Run(async () => await Service<ProcedureUsageService>().FindAsync(name, ct));

    [HttpGet("import")]
    public Task<IActionResult> Import(string connection, CancellationToken ct)
        => Run(async () => await Editor.ImportableAsync(connection, ct));

    [HttpGet("limit")]
    public Task<IActionResult> NameLimit(string connection, CancellationToken ct)
        => Run(async () => new { limit = await Service<DatabaseProcedureExecutor>().NameLimitAsync(connection, ct) });

    [HttpPost("{operation}")]
    public Task<IActionResult> Change(string operation, [FromBody] JsonElement body, CancellationToken ct) => Run(async () =>
    {
        var request = body.Deserialize<ProcedureChange>(ProcedureStore.Json) ?? throw new ArgumentException("Supply a change.");
        if (Service<CodeCompilation>().ReadOnly) throw new ProcedureConflictException("The editor is read-only.");
        if (operation != "test") return await Editor.ChangeAsync(operation, request, ct);
        var success = false;
        try
        {
            var entry = (await Service<ProcedureCatalog>().LoadAsync(ct, true)).Find(request.Name ?? "");
            if (entry is not { Available: true }) throw new ProcedureConflictException("Save a working procedure before testing.");
            DataSourceUser user;
            ClaimsPrincipal principal;
            switch (request.TestAs)
            {
                case "MemberGroups":
                    var selected = (request.Groups ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                    if (selected.Length > UmbracoDataSourceUsers.MaxGroups) throw new ArgumentException("Too many Member groups.");
                    var groups = (await Service<IMemberGroupService>().GetAllAsync()).Select(g => g.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    if (!selected.All(groups.Contains)) throw new ArgumentException("Select current Member groups.");
                    user = new DataSourceUser("test-member", null, "Test Member", null, selected, false);
                    principal = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, user.Key),
                        new Claim(ApplicationAccessPolicy.AccountKeyClaim, user.Key),
                        new Claim(ClaimTypes.Name, "Test Member") }.Concat(selected.Select(g => new Claim(ClaimTypes.Role, g))), IdentityConstants.ApplicationScheme));
                    break;
                case "Anonymous":
                    user = DataSourceUser.Anonymous;
                    principal = new ClaimsPrincipal(new ClaimsIdentity());
                    break;
                case "Administrator" or null:
                    var actor = Service<IBackOfficeSecurityAccessor>().BackOfficeSecurity?.CurrentUser
                        ?? throw new ProcedureAccessException("No active administrator.");
                    principal = new ClaimsPrincipal(new ClaimsIdentity([
                        new Claim(ClaimTypes.NameIdentifier, actor.Key.ToString("D")), new Claim(ClaimTypes.Name, actor.Username ?? ""),
                    ], Constants.Security.BackOfficeAuthenticationType));
                    user = await Service<IDataSourceUserResolver>().ResolveAsync(principal, ct) ?? throw new ProcedureAccessException("No active administrator.");
                    break;
                default: throw new ArgumentException("Choose a test identity.");
            }
            var administrator = HttpContext.User;
            Procedures.ProcedureResult result;
            try
            {
                HttpContext.User = principal;
                result = await Service<ProcedureRunner>().TestAsync(entry, user, principal, request.Arguments, ct);
            }
            finally { HttpContext.User = administrator; }
            success = true;
            return new { status = result.HasRowSet || result.Outputs.Count != 0 || result.Scalar != null ? 200 : 204,
                result.Rows, result.Outputs, result.Scalar };
        }
        finally { await Editor.AuditAsync("test", request.Name, success); }
    });

    private async Task<IActionResult> Run(Func<Task<object>> action)
    {
        Response.Headers.CacheControl = "no-store";
        try { return Ok(JsonSerializer.SerializeToElement(await action(), ProcedureStore.Json)); }
        catch (ProcedureConflictException error) { return Problem(error.Message, statusCode: 409); }
        catch (ProcedureAccessException) { return Forbid(); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (FileNotFoundException) { return Problem("The procedure or source file is missing.", statusCode: 404); }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return Problem(DatabaseProviderError.Describe(error), statusCode: 422);
        }
    }
}
