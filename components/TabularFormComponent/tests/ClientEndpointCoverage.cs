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
        await tabular.ListEarlierAsync("row");
        await tabular.ListNewAsync();
        await tabular.SaveAsync([]);
        var mapped = new HashSet<string>(StringComparer.Ordinal);
        foreach (var endpoint in services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>())
        {
            var path = "/" + endpoint.RoutePattern.RawText?.Trim('/');
            if (!new[] { "/api/forms/", "/api/tabular/" }.Any(prefix => path.StartsWith(prefix, StringComparison.Ordinal))) continue;
            path = path.Replace("{pageKey:guid}", page.ToString()).Replace("{blockKey:guid}", block.ToString()).Replace("{formKey:guid}", block.ToString())
                .Replace("{submissionKey:guid}", submission.ToString()).Replace("{key}", "record").Replace("{id:long}", "42")
                .Replace("{beforeRow}", "row");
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
