using System.Net;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pressroom.Client;
using Umbraco.Cms.Api.Management.Controllers;
using Umbraco.Cms.Api.Management.Routing;
using Umbraco.Cms.Core.Models;
using AurorisNet.AppBlocks.Authentication;
using Umbraco.Cms.Web.Common.Authorization;

namespace AurorisNet.AppBlocks.Documents.Management;

[ApiVersion("1.0")]
[VersionedApiBackOfficeRoute("appblocks/documents")]
[ApiExplorerSettings(GroupName = "AppBlocks.Documents")]
[Authorize(Policy = AuthorizationPolicies.SectionAccessSettings)]
[Authorize(Policy = AppBlocksAuthorization.AdministratorPolicy)]
public sealed class DocumentsSettingsController(DocumentSettingsStore settings, DocumentOutputService outputs)
    : ManagementApiControllerBase
{
    private const string AuditEntity = "AppBlocks Documents";

    [HttpGet("settings")]
    public IActionResult Get()
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(settings.List());
    }

    [HttpPost("configurations")]
    public async Task<IActionResult> Save(SavePressroomConfiguration request, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            if (request.Output?.StartsWith("printer:", StringComparison.Ordinal) == true)
            {
                var available = await outputs.DiscoverPrintersAsync(new(request.Id, request.Url, request.ApiKey, request.ClearApiKey, request.TimeoutSeconds), ct);
                if (!available.Printers.Contains(request.Output[8..], StringComparer.OrdinalIgnoreCase))
                    return Problem("That printer is no longer exposed by Pressroom. Refresh the printer list and select an available output.", statusCode: 422);
            }
            var saved = await settings.SaveConfigurationAsync(request, ct);
            // The address and output say what changed. The key never does, only that it was given or cleared.
            await AurorisNet.AppBlocks.Management.BackOfficeAudit.RecordAsync(HttpContext, AuditType.Save, AuditEntity, $"Saved the Pressroom configuration \"{saved.Name}\" ({saved.Output} at {saved.Url})"
                + (request.ClearApiKey ? " and cleared its API key" : string.IsNullOrEmpty(request.ApiKey) ? "" : " with a new API key"));
            return Ok(saved);
        }
        catch (ArgumentException error) { return Problem(error.Message, statusCode: 422); }
        catch (KeyNotFoundException error) { return Problem(error.Message, statusCode: 404); }
        catch (Exception error) when (DiscoveryFailure(error, ct)) { return DiscoveryProblem(error); }
    }

    [HttpDelete("configurations/{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            var name = settings.List().Configurations.FirstOrDefault(item => item.Id == id)?.Name;
            await settings.DeleteAsync(id, ct);
            await AurorisNet.AppBlocks.Management.BackOfficeAudit.RecordAsync(HttpContext, AuditType.Delete, AuditEntity, $"Deleted the Pressroom configuration \"{name}\"");
            return Ok(settings.List());
        }
        catch (KeyNotFoundException error) { return Problem(error.Message, statusCode: 404); }
    }

    [HttpPost("printers")]
    public async Task<IActionResult> Printers(DiscoverPressroomPrinters request, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        try { return Ok(await outputs.DiscoverPrintersAsync(request, ct)); }
        catch (ArgumentException error) { return Problem(error.Message, statusCode: 422); }
        catch (KeyNotFoundException error) { return Problem(error.Message, statusCode: 404); }
        catch (Exception error) when (DiscoveryFailure(error, ct)) { return DiscoveryProblem(error); }
    }

    private static bool DiscoveryFailure(Exception error, CancellationToken ct)
        => error is PressroomException or HttpRequestException or System.Text.Json.JsonException or IOException
                or System.Security.Cryptography.CryptographicException
            || error is OperationCanceledException && !ct.IsCancellationRequested;

    // The client reports an error status as a PressroomException. An HttpRequestException is a failed connection or an
    // answer that is not a printer list, and normally has no status.
    private IActionResult DiscoveryProblem(Exception error)
    {
        var status = error switch {
            PressroomException refused => refused.StatusCode,
            HttpRequestException failed => failed.StatusCode,
            _ => null,
        };
        return Problem(status switch {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                => "Pressroom rejected the API key. Check the key and try loading printers again.",
            >= HttpStatusCode.InternalServerError
                => $"Pressroom answered with a server error (HTTP {(int)status}). Check the Pressroom service and its log, then try again. PDF remains available as an output.",
            _ => "The printer list could not be loaded from Pressroom. Check the URL, API key and service availability. PDF remains available as an output.",
        }, statusCode: 502);
    }
}
