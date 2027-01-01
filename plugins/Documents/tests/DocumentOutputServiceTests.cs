using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using AurorisNet.AppBlocks.DocumentOutput;
using AurorisNet.AppBlocks.Documents.Management;

namespace AurorisNet.AppBlocks.Documents.Tests;

public sealed class DocumentOutputServiceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pdf_stream_honours_the_deadline_and_caller_cancellation_after_headers(bool disconnect)
    {
        using var site = new DocumentSettingsTests.SettingsSite();
        var config = await site.Store.SaveConfigurationAsync(new(null, "Slow PDF", "https://pdf.example/", TimeoutSeconds: disconnect ? 60 : 0.5));
        var body = new StalledPdf();
        var content = new StreamContent(body);
        content.Headers.ContentType = new("application/pdf");
        var factory = new Factory(_ => new(HttpStatusCode.OK) { Content = content });
        using var caller = new CancellationTokenSource();
        using (var result = Assert.IsType<DocumentFileResult>(await Service(site, factory).SubmitAsync(config.Id, new("<p>Test</p>"), caller.Token)))
        {
            Assert.False(result.IsHtmlFallback);
            var copy = result.Content.CopyToAsync(Stream.Null, TestContext.Current.CancellationToken);
            if (disconnect) caller.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => copy.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        Assert.False(body.CanRead);
        Assert.Equal(1, factory.Calls);
        Assert.Equal(1, factory.Disposals);
    }

    private sealed class StalledPdf : MemoryStream
    {
        public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken ct)
            => Task.Delay(Timeout.Infinite, ct);
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
    }

    [Fact]
    public async Task Discovery_uses_saved_credentials_and_returns_only_real_printer_identifiers()
    {
        using var site = new DocumentSettingsTests.SettingsSite();
        var factory = new Factory(request => {
            Assert.Equal("https://configured.example/v1/printers", request.RequestUri!.ToString());
            Assert.Equal("configured-secret", request.Headers.GetValues("X-Api-Key").Single());
            return Json("{\"printers\":[\"office\",\"reception\",\"office\"]}");
        });
        var result = await Service(site, factory).DiscoverPrintersAsync(new(DocumentSettingsStore.ConfiguredId, "https://configured.example/"));
        Assert.Equal(new[] { "office", "reception" }, result.Printers);
        Assert.Equal(1, factory.Calls);
        Assert.Equal(1, factory.Disposals);
    }

    [Fact]
    public async Task Discovery_without_a_key_does_not_call_the_service()
    {
        using var site = new DocumentSettingsTests.SettingsSite();
        var factory = new Factory(_ => throw new Exception("Unexpected network call."));
        await Assert.ThrowsAsync<ArgumentException>(() => Service(site, factory).DiscoverPrintersAsync(new(null, "https://anonymous.example/")));
        Assert.Equal(0, factory.Calls);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"printers\":[\"bad printer\"]}")]
    [InlineData("{\"printers\":[12]}")]
    public async Task Malformed_printer_responses_are_rejected(string body)
    {
        using var site = new DocumentSettingsTests.SettingsSite();
        await Assert.ThrowsAsync<HttpRequestException>(() => Service(site, new(_ => Json(body))).DiscoverPrintersAsync(new(DocumentSettingsStore.ConfiguredId, "https://configured.example/")));
    }

    [Theory]
    [InlineData(401, "rejected the API key")]
    [InlineData(403, "rejected the API key")]
    [InlineData(500, "server error (HTTP 500)")]
    [InlineData(503, "server error (HTTP 503)")]
    [InlineData(404, "could not be loaded")]
    // An answer that is not a printer list, and a connection that fails.
    [InlineData(200, "could not be loaded")]
    [InlineData(0, "could not be loaded")]
    public async Task The_settings_screen_says_why_the_printers_could_not_be_loaded(int status, string expected)
    {
        using var site = new DocumentSettingsTests.SettingsSite();
        var factory = new Factory(_ => status == 0 ? throw new HttpRequestException("Connection refused") : Json("{}", (HttpStatusCode)status));
        var controller = new DocumentsSettingsController(site.Store, Service(site, factory)) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
        // Loading the list, and saving a printer that the list has to hold.
        foreach (var answer in new[] {
            await controller.Printers(new(DocumentSettingsStore.ConfiguredId, "https://configured.example/"), default),
            await controller.Save(new(DocumentSettingsStore.ConfiguredId, "Office", "https://configured.example/", "printer:office"), default),
        })
        {
            var problem = Assert.IsType<ProblemDetails>(Assert.IsType<ObjectResult>(answer).Value);
            Assert.Equal(502, problem.Status);
            Assert.Contains(expected, problem.Detail);
        }
        Assert.False(site.Store.List().Saved);
    }

    [Fact]
    public async Task Pdf_is_anonymous_and_stream_ownership_lasts_until_the_result_is_disposed()
    {
        using var site = new DocumentSettingsTests.SettingsSite();
        var config = await site.Store.SaveConfigurationAsync(new(null, "Anonymous PDF", "https://anonymous.example/root/"));
        var content = new TrackedContent(Encoding.ASCII.GetBytes("%PDF-1.7"));
        content.Headers.ContentType = new("application/pdf");
        var factory = new Factory(request => {
            Assert.Equal("https://anonymous.example/root/v1/render", request.RequestUri!.ToString());
            Assert.False(request.Headers.Contains("X-Api-Key"));
            using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            Assert.False(body.RootElement.TryGetProperty("disposition", out _));
            Assert.Equal("A4", body.RootElement.GetProperty("options").GetProperty("pageSize").GetString());
            Assert.True(body.RootElement.GetProperty("options").GetProperty("landscape").GetBoolean());
            Assert.True(!body.RootElement.TryGetProperty("printer", out var printer) || printer.ValueKind == JsonValueKind.Null);
            return new(HttpStatusCode.OK) { Content = content };
        });
        var service = Service(site, factory);
        var result = Assert.IsType<DocumentFileResult>(await service.SubmitAsync(config.Id, new("<html>Report</html>", "report.pdf",
            new() { PageSize = new("A4"), Landscape = true })));
        Assert.Equal(DocumentOutputKind.Pdf, result.Output);
        Assert.False(content.Disposed);
        Assert.Equal(0, factory.Disposals);
        Assert.Equal("%PDF-1.7", await new StreamReader(result.Content).ReadToEndAsync());
        await result.DisposeAsync();
        Assert.True(content.Disposed);
        Assert.Equal(1, factory.Disposals);
        Assert.DoesNotContain("anonymous.example", JsonSerializer.Serialize(service.GetDestinations()));
        Assert.Equal("AppBlocks.Abstractions", typeof(IDocumentOutputService).Assembly.GetName().Name);
    }

    [Fact]
    public async Task Printer_submission_uses_its_selected_configuration_and_returns_a_receipt_once()
    {
        using var site = new DocumentSettingsTests.SettingsSite();
        var config = await site.Store.SaveConfigurationAsync(new(null, "Reception", "https://printing.example/", "printer:reception", "print-key"));
        var factory = new Factory(request => {
            Assert.Equal("print-key", request.Headers.GetValues("X-Api-Key").Single());
            using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            Assert.Equal("reception", body.RootElement.GetProperty("printer").GetString());
            return Json("{\"jobId\":\"submission-1\",\"printer\":\"reception\",\"status\":\"submitted\",\"pageCount\":2}", HttpStatusCode.Accepted);
        });
        using var result = Assert.IsType<DocumentPrintResult>(await Service(site, factory).SubmitAsync(config.Id, new("<html>Report</html>")));
        Assert.Equal("submission-1", result.JobId);
        Assert.Equal(2, result.PageCount);
        Assert.Equal(DocumentOutputKind.Printer, result.Output);
        Assert.Equal(1, factory.Calls);
        Assert.Equal(1, factory.Disposals);
    }

    [Theory]
    [InlineData(401, false)]
    [InlineData(400, false)]
    [InlineData(503, true)]
    [InlineData(0, true)]
    [InlineData(-1, true)]
    public async Task Print_failures_report_uncertainty_and_never_retry_or_fall_back(int status, bool uncertain)
    {
        using var site = new DocumentSettingsTests.SettingsSite();
        var config = await site.Store.SaveConfigurationAsync(new(null, "Office", "https://printing.example/", "printer:office", "key"));
        var factory = new Factory(_ => status switch {
            0 => throw new HttpRequestException("Connection lost"),
            -1 => throw new TaskCanceledException("Timed out"),
            _ => new((HttpStatusCode)status),
        });
        var error = await Assert.ThrowsAsync<DocumentPrintException>(() => Service(site, factory).SubmitAsync(config.Id, new("<html>Report</html>")));
        Assert.Equal(uncertain, error.MayHavePrinted);
        Assert.Equal(1, factory.Calls);
        Assert.Equal(1, factory.Disposals);
    }

    [Fact]
    public async Task Missing_configuration_never_uses_another_destination()
    {
        using var site = new DocumentSettingsTests.SettingsSite();
        var factory = new Factory(_ => throw new Exception("Unexpected request"));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => Service(site, factory).SubmitAsync(Guid.NewGuid(), new("<html>Report</html>")));
        Assert.Equal(0, factory.Calls);
    }

    [Fact]
    public async Task A_hand_edited_output_is_left_out_of_the_destinations_rather_than_breaking_them()
    {
        using var site = new DocumentSettingsTests.SettingsSite();
        await site.Store.DeleteAsync(DocumentSettingsStore.ConfiguredId);
        var pdf = await site.Store.SaveConfigurationAsync(new(null, "Browser PDF", "https://pdf.example/"));
        var path = Path.Combine(site.Root, "App_Data/AppBlocks/documents.json");
        var stored = JsonSerializer.Deserialize<StoredPressroomConfigurations>(await File.ReadAllTextAsync(path))!;
        StoredPressroomConfiguration html = new(Guid.NewGuid(), "Edited", "https://pdf.example/", null, "html", 65), missing = html with { Id = Guid.NewGuid(), Name = "Blank", Output = null! };
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(stored with { Configurations = [.. stored.Configurations, html, missing] }));

        var factory = new Factory(_ => throw new Exception("Unexpected request"));
        var destination = Assert.Single(Service(site, factory).GetDestinations());
        Assert.Equal((pdf.Id, DocumentOutputKind.Pdf), (destination.Id, destination.Output));
        // Settings still lists it, so it can be corrected or deleted; submitting to it says what is wrong.
        Assert.Equal(3, site.Store.List().Configurations.Count);
        var refused = await Assert.ThrowsAsync<KeyNotFoundException>(() => Service(site, factory).SubmitAsync(html.Id, new("<html>Report</html>")));
        Assert.Contains("neither PDF nor a printer", refused.Message);
        Assert.Equal(0, factory.Calls);
    }

    [Fact]
    public async Task Only_printer_configurations_do_not_turn_template_document_GETs_into_print_jobs()
    {
        using var site = new DocumentSettingsTests.SettingsSite();
        await site.Store.DeleteAsync(DocumentSettingsStore.ConfiguredId);
        await site.Store.SaveConfigurationAsync(new(null, "Office", "https://printing.example/", "printer:office", "key"));
        var factory = new Factory(_ => throw new Exception("GET must not print"));
        using var result = await Service(site, factory).RenderDefaultPdfAsync(new() { Html = "<h1>Print in browser</h1>", FileName = "report.pdf" }, default);
        Assert.Equal(DocumentOutputKind.Html, result.Output);
        Assert.Equal(0, factory.Calls);
    }

    [Fact]
    public async Task A_pdf_key_saved_under_lost_data_protection_keys_opens_the_html_document()
    {
        using var site = new DocumentSettingsTests.SettingsSite(new());
        await site.Store.SaveConfigurationAsync(new(null, "PDF", "https://pdf.example/", ApiKey: "secret-key"));
        // The same settings file read with another key ring, as after the site's Data Protection keys are lost.
        var otherKeyRing = new DocumentSettingsStore(site.Configuration, new DocumentSettingsTests.TestEnvironment { ContentRootPath = site.Root },
            new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());
        var factory = new Factory(_ => throw new Exception("No render call expected."));
        using var result = await new DocumentOutputService(factory, NullLogger<DocumentOutputService>.Instance, otherKeyRing,
            DocumentSettingsTests.NoSiteTimeZone())
            .RenderDefaultPdfAsync(new() { Html = "<h1>Report</h1>", FileName = "report.pdf" }, default);
        Assert.Equal(DocumentOutputKind.Html, result.Output);
        Assert.Equal(0, factory.Calls);
    }

    private static DocumentOutputService Service(DocumentSettingsTests.SettingsSite site, Factory factory)
        => new(factory, NullLogger<DocumentOutputService>.Instance, site.Store, DocumentSettingsTests.NoSiteTimeZone());
    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    private sealed class Factory(Func<HttpRequestMessage, HttpResponseMessage> respond) : IHttpClientFactory
    {
        public int Calls { get; private set; }
        public int Disposals { get; private set; }
        public HttpClient CreateClient(string name)
        {
            Assert.Equal(DocumentOutputService.ClientName, name);
            return new(new Handler(request => { Calls++; return respond(request); }, () => Disposals++));
        }
        private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond, Action dispose) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(respond(request));
            protected override void Dispose(bool disposing) { if (disposing) dispose(); base.Dispose(disposing); }
        }
    }
    private sealed class TrackedContent(byte[] bytes) : ByteArrayContent(bytes)
    {
        public bool Disposed { get; private set; }
        protected override void Dispose(bool disposing) { if (disposing) Disposed = true; base.Dispose(disposing); }
    }
}
