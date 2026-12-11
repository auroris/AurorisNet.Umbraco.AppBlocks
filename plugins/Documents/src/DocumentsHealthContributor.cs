using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using AurorisNet.AppBlocks.Databases;

namespace AurorisNet.AppBlocks.Documents;

/// <summary>
/// Health lines for Documents. It reads the settings and asks each configured Pressroom server the one call the package
/// already makes (<see cref="DocumentOutputService.ProbePath"/>), concurrently and capped, without following redirects.
/// It never reports an API key or a Pressroom address.
/// </summary>
internal sealed class DocumentsHealthContributor(DocumentSettingsStore settings, DocumentOutputService output) : IAppBlocksHealthReporter
{
    /// <summary>The longest any one probe may take, whatever the configured HttpClient timeout is.</summary>
    internal static readonly TimeSpan ProbeCap = TimeSpan.FromSeconds(4);

    public string Label => "Documents";

    public async Task<IReadOnlyList<AppBlocksHealthLine>> ReportAsync(CancellationToken ct)
    {
        PressroomConfigurationList list;
        try { list = settings.List(); }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException or CryptographicException)
        {
            return [Error("The saved Pressroom settings file cannot be read. Enter the Pressroom settings again under the Documents settings screen.")];
        }
        catch (Exception error) when (error is not OperationCanceledException) { return [new(AppBlocksHealthSeverity.Warning, "The Pressroom settings could not be checked.")]; }

        var problems = new List<AppBlocksHealthLine>();
        var probes = new List<Task<AppBlocksHealthLine?>>();
        foreach (var item in list.Configurations)
        {
            var name = string.IsNullOrWhiteSpace(item.Name) ? "A configuration" : $"'{item.Name}'";
            var addressValid = DocumentSettingsStore.ValidAddress(item.Url.Trim());
            if (!addressValid)
                problems.Add(Error($"{name} has a Pressroom address that is not a valid absolute http or https URL (without credentials, a query or a fragment). Correct it under the Documents settings screen."));
            var keyUnreadable = item.HasApiKey && Unreadable(item.Id);
            if (keyUnreadable)
                problems.Add(Error($"The saved Pressroom API key for {name} cannot be read, usually because the site's Data Protection keys were lost. Enter the Pressroom settings again under the Documents settings screen."));
            if (addressValid && !keyUnreadable) probes.Add(ProbeAsync(item, name, ct));
        }
        problems.AddRange((await Task.WhenAll(probes)).OfType<AppBlocksHealthLine>());
        if (!list.Configurations.Any(c => c.Output == "pdf"))
            problems.Add(new(AppBlocksHealthSeverity.Information, "PDF output is not set up. HTML documents work without Pressroom; add a PDF configuration under the Documents settings screen to offer PDF."));
        return problems;
    }

    private bool Unreadable(Guid id)
    {
        try { settings.Resolve(id); return false; }
        catch (InvalidOperationException error) when (error.InnerException is CryptographicException) { return true; }
        catch { return false; }
    }

    private static AppBlocksHealthLine Error(string message) => new(AppBlocksHealthSeverity.Error, message);
    private static AppBlocksHealthLine Warn(string message) => new(AppBlocksHealthSeverity.Warning, message);

    /// <summary>Null when Pressroom answered with success; otherwise the line to report.</summary>
    private async Task<AppBlocksHealthLine?> ProbeAsync(PressroomConfigurationInfo item, string name, CancellationToken ct)
    {
        try
        {
            var destination = settings.Resolve(item.Id);
            using var client = output.CreateClient(destination);
            using var cap = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cap.CancelAfter(ProbeCap);
            using var health = await client.GetAsync("v1/health", HttpCompletionOption.ResponseHeadersRead, cap.Token);
            using var printers = health.IsSuccessStatusCode && (item.HasApiKey || item.Output != "pdf")
                ? await client.GetAsync(DocumentOutputService.ProbePath, HttpCompletionOption.ResponseHeadersRead, cap.Token)
                : null;
            var response = printers ?? health;
            if (response.IsSuccessStatusCode) return null;
            var status = (int)response.StatusCode;
            return response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                ? Error(item.HasApiKey
                    ? $"Pressroom for {name} answered {status}: the saved API key was not accepted. Enter the Pressroom settings again under the Documents settings screen."
                    : $"Pressroom for {name} answered {status}: it refused the request and no API key is saved. Add an API key under the Documents settings screen.")
                : Warn($"Pressroom for {name} answered with status {status}, not success.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or TimeoutException)
        {
            return Warn($"Pressroom for {name} is unreachable: no answer within {ProbeCap.TotalSeconds:0} seconds, or the connection failed.");
        }
        catch (Exception)
        {
            return Warn($"Pressroom for {name} could not be checked.");
        }
    }
}
