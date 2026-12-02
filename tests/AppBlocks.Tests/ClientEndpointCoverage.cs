using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace AurorisNet.AppBlocks.Tests;

internal static class ClientEndpointCoverage
{
    public static async Task CheckAsync(IServiceProvider services)
    {
        var page = Guid.NewGuid();
        var block = Guid.NewGuid();
        var submission = Guid.NewGuid();
        var handler = new RecordingHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://site.example") };
        var forms = new FormsClient(http, "", page, block);
        await forms.LoadAsync();
        await forms.CreateAsync(new { });
        await forms.UpdateAsync("record", null, new { });
        using var deleted = await forms.DeleteAsync("record", null);
        var tabular = new TabularClient(http, "", page, block);
        await tabular.ListAsync();
        await tabular.ListNewAsync();
        await tabular.SaveAsync([]);
        var files = new AttachmentsClient(http, "", page, block);
        var file = new AttachmentFile("test.txt", "text/plain", [1]);
        await files.ListAsync();
        await files.UploadAsync(file);
        await files.RenameAsync(42, "other.txt");
        using var download = await files.DownloadAsync(42);
        using var remove = await files.RemoveAsync(42);
        await files.ListPendingAsync(submission);
        await files.UploadPendingAsync(submission, file);
        await files.RenamePendingAsync(submission, 42, "other.txt");
        using var pendingDownload = await files.DownloadPendingAsync(submission, 42);
        using var pendingRemove = await files.RemovePendingAsync(submission, 42);
        await files.AdoptAsync(submission, "record");

        var mapped = new HashSet<string>(StringComparer.Ordinal);
        foreach (var endpoint in services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>())
        {
            var path = "/" + endpoint.RoutePattern.RawText?.Trim('/');
            if (!new[] { "/api/forms/", "/api/tabular/", "/api/attachments/" }.Any(prefix => path.StartsWith(prefix, StringComparison.Ordinal))) continue;
            path = path.Replace("{pageKey:guid}", page.ToString()).Replace("{blockKey:guid}", block.ToString()).Replace("{formKey:guid}", block.ToString())
                .Replace("{submissionKey:guid}", submission.ToString()).Replace("{key}", "record").Replace("{id:long}", "42");
            foreach (var method in endpoint.Metadata.GetRequiredMetadata<HttpMethodMetadata>().HttpMethods) mapped.Add(method + " " + path.TrimEnd('/'));
        }
        Assert.Equal(mapped.Order().ToArray(), handler.Requests.Order().ToArray());
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public HashSet<string> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.Method + " " + request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { definitionVersion = "1", antiforgeryToken = "token" }) });
        }
    }
}
