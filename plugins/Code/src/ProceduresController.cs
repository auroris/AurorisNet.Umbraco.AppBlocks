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
        var request = body.Deserialize<ProcedureChange>(ProcedureStore.Json) ?? throw new ArgumentException("Provide procedure details.");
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
            try
            {
                HttpContext.User = principal;
                var result = await Service<ProcedureRunner>().TestAsync(entry, user, principal, request.Arguments, ct);
                var (status, shaped) = ProcedureRunner.ShapePreview(entry.Definition, result);
                success = status < 400;
                return new { status, body = shaped, result.Rows, result.Outputs, result.Scalar };
            }
            catch (ProcedureAccessException)
            {
                var denied = user.IsAnonymous ? 401 : 403;
                var title = user.IsAnonymous ? "Unauthorized" : "Forbidden";
                return new { status = denied, body = (object)new { status = denied, title }, error = "The procedure refused access for the selected test caller." };
            }
            catch (Procedures.ProcedureBindingException binding)
            {
                return new { status = 400, body = (object)new { status = 400, title = "Bad Request", errors = binding.Errors }, error = binding.Message };
            }
            catch (ProcedureRefusal refusal)
            {
                return new { status = 422, body = (object)new { status = 422, title = refusal.Message,
                    errors = new Dictionary<string, string[]> { [refusal.Field ?? ""] = [refusal.Message] } }, error = refusal.Message };
            }
            catch (ProcedureLimitException limit)
            {
                return new { status = 422, body = (object)new { status = 422, title = limit.Message,
                    errors = new Dictionary<string, string[]> { [""] = [limit.Message] } }, error = limit.Message };
            }
            catch (Exception timeout) when (DatabaseProcedureExecutor.IsTimeout(timeout))
            {
                return new { status = 503, body = (object)new { status = 503, title = "Service Unavailable" }, error = "The procedure timed out." };
            }
            finally { HttpContext.User = administrator; }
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
