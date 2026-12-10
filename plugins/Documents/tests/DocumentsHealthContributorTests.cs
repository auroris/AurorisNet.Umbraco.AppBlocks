using System.Diagnostics;
using System.Net;
using AurorisNet.AppBlocks.Databases;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using static AurorisNet.AppBlocks.Documents.Tests.DocumentSettingsTests;

namespace AurorisNet.AppBlocks.Documents.Tests;

public sealed class DocumentsHealthContributorTests
{
    private static async Task<AppBlocksHealthLine[]> Problems(DocumentSettingsStore store, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? respond = null)
    {
        var service = new DocumentOutputService(new Factory(respond ?? ((_, _) => throw new Exception("Unexpected network call."))),
            NullLogger<DocumentOutputService>.Instance, store, NoSiteTimeZone());
        return [.. await new DocumentsHealthContributor(store, service).ReportAsync(CancellationToken.None)];
    }

    private static string Single(AppBlocksHealthLine[] lines, AppBlocksHealthSeverity? severity = null)
    {
        var line = Assert.Single(lines);
        if (severity is { } expected) Assert.Equal(expected, line.Severity);
        return line.Message;
    }

    private static Task<HttpResponseMessage> Answer(HttpStatusCode status) => Task.FromResult(new HttpResponseMessage(status));

    [Fact]
    public async Task A_reachable_pdf_configuration_reports_nothing_and_sends_the_key_as_a_header()
    {
        using var site = new SettingsSite();
        HttpRequestMessage? seen = null;
        Assert.Empty(await Problems(site.Store, (request, _) => { seen = request; return Answer(HttpStatusCode.OK); }));
        Assert.Equal("https://configured.example/" + DocumentOutputService.ProbePath, seen!.RequestUri!.ToString());
        Assert.DoesNotContain("configured-secret", seen.RequestUri.ToString());
        Assert.Equal("configured-secret", Assert.Single(seen.Headers.GetValues("X-Api-Key")));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task A_refused_key_is_reported_by_configuration_name(HttpStatusCode status)
    {
        using var site = new SettingsSite();
        var line = Single(await Problems(site.Store, (_, _) => Answer(status)), AppBlocksHealthSeverity.Error);
        Assert.Contains("Pressroom PDF", line);
        Assert.Contains($"{(int)status}", line);
        Assert.Contains("saved API key was not accepted", line);
        Assert.DoesNotContain("configured-secret", line);
        Assert.DoesNotContain("configured.example", line);
    }

    [Fact]
    public async Task Another_failure_status_and_a_redirect_are_reported_with_the_code()
    {
        using var site = new SettingsSite();
        Assert.Contains("status 503", Single(await Problems(site.Store, (_, _) => Answer(HttpStatusCode.ServiceUnavailable)), AppBlocksHealthSeverity.Warning));
        Assert.Contains("status 302", Single(await Problems(site.Store, (_, _) => Answer(HttpStatusCode.Found)), AppBlocksHealthSeverity.Warning));
    }

    [Fact]
    public async Task A_connection_failure_is_unreachable()
    {
        using var site = new SettingsSite();
        var line = Single(await Problems(site.Store, (_, _) => throw new HttpRequestException("dns failure for configured.example")), AppBlocksHealthSeverity.Warning);
        Assert.Contains("unreachable", line);
        Assert.DoesNotContain("configured.example", line);
    }

    [Fact]
    public async Task A_server_that_never_answers_is_unreachable_within_the_cap_whatever_the_client_timeout_is()
    {
        using var site = new SettingsSite(new() { ["AppBlocks:Documents:Pressroom:Url"] = "https://configured.example/", ["AppBlocks:Documents:Pressroom:TimeoutSeconds"] = "600" });
        var watch = Stopwatch.StartNew();
        var line = Single(await Problems(site.Store, async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return new(); }), AppBlocksHealthSeverity.Warning);
        Assert.Contains("unreachable", line);
        Assert.True(watch.Elapsed < DocumentsHealthContributor.ProbeCap + TimeSpan.FromSeconds(3), $"Took {watch.Elapsed}.");
        Assert.True(DocumentsHealthContributor.ProbeCap <= TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Several_configurations_are_probed_together_and_each_is_named()
    {
        using var site = new SettingsSite(new());
        await site.Store.SaveConfigurationAsync(new(null, "First", "https://first.example/", ApiKey: "key-one"));
        await site.Store.SaveConfigurationAsync(new(null, "Second", "https://second.example/"));
        var watch = Stopwatch.StartNew();
        var lines = await Problems(site.Store, async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return new(); });
        Assert.Equal(2, lines.Length);
        Assert.Contains(lines, l => l.Message.Contains("'First'") && l.Message.Contains("unreachable") && l.Severity == AppBlocksHealthSeverity.Warning);
        Assert.Contains(lines, l => l.Message.Contains("'Second'") && l.Message.Contains("unreachable") && l.Severity == AppBlocksHealthSeverity.Warning);
        Assert.True(watch.Elapsed < DocumentsHealthContributor.ProbeCap + TimeSpan.FromSeconds(3), $"Took {watch.Elapsed}.");
    }

    [Fact]
    public async Task Without_any_configuration_pdf_is_reported_as_not_set_up_and_nothing_is_called()
    {
        using var site = new SettingsSite(new());
        var line = Single(await Problems(site.Store), AppBlocksHealthSeverity.Information);
        Assert.Contains("PDF output is not set up", line);
        Assert.Contains("HTML documents work without Pressroom", line);
    }

    [Fact]
    public async Task Unreadable_protected_values_say_to_enter_the_settings_again_without_a_secret_or_a_call()
    {
        using var site = new SettingsSite(new());
        await site.Store.SaveConfigurationAsync(new(null, "PDF", "https://pdf.example/", ApiKey: "secret-key"));
        var otherKeyRing = new DocumentSettingsStore(site.Configuration, new TestEnvironment { ContentRootPath = site.Root }, new EphemeralDataProtectionProvider());
        var line = Single(await Problems(otherKeyRing), AppBlocksHealthSeverity.Error);
        Assert.Contains("cannot be read", line);
        Assert.Contains("Enter the Pressroom settings again under the Documents settings screen", line);
        Assert.DoesNotContain("secret-key", line);
        Assert.DoesNotContain("pdf.example", line);
    }

    [Fact]
    public async Task A_settings_file_that_cannot_be_parsed_is_reported_and_does_not_throw()
    {
        using var site = new SettingsSite(new());
        var path = Path.Combine(site.Root, "App_Data", "AppBlocks", "documents.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "{ not json");
        var line = Single(await Problems(site.Store), AppBlocksHealthSeverity.Error);
        Assert.Contains("settings file cannot be read", line);
    }

    [Theory]
    [InlineData("relative/address")]
    [InlineData("ftp://pressroom.example/")]
    [InlineData("https://user:password@pressroom.example/")]
    public async Task An_invalid_address_is_reported_without_printing_it_or_probing(string address)
    {
        using var site = new SettingsSite(new() { ["AppBlocks:Documents:Pressroom:Url"] = address });
        var line = Single(await Problems(site.Store), AppBlocksHealthSeverity.Error);
        Assert.Contains("not a valid absolute http or https URL", line);
        Assert.DoesNotContain("password", line);
        Assert.DoesNotContain(address, line);
    }

    private sealed class Factory(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new Handler(respond));
        private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => respond(request, ct);
        }
    }
}
