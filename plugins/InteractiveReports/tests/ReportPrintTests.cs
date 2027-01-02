using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.DocumentOutput;
using AurorisNet.AppBlocks.InteractiveReports.Reports;
using InteractiveReport.AspNetCore;
using InteractiveReport.Client.FileDownload;
using InteractiveReport.Core.Execution;
using InteractiveReport.Core.Model;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AurorisNet.AppBlocks.InteractiveReports.Tests;

public sealed class ReportPrintTests
{
    [Fact]
    public async Task Print_refusals_use_the_visitors_language()
    {
        await using var site = await Site.Start();
        site.Client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("fr-CA");
        await site.Options();
        using var response = await site.Client.PostAsJsonAsync("/api/reports/orders/print/submit", new { token = "expired" });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("L’aperçu avant impression a expiré. Générez un nouvel aperçu.", (await Read(response)).GetProperty("title").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Html_download_uses_the_print_document_without_requiring_or_calling_Documents(bool install)
    {
        await using var site = await Site.Start(install);
        var state = JsonSerializer.SerializeToElement(site.Request("all")).GetProperty("document");
        // HTML is a read-only export: no destination selection or print antiforgery token required.
        var response = await site.Client.PostAsJsonAsync("/api/download/orders/html", state);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("utf-8", response.Content.Headers.ContentType.CharSet);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Contains(".html", response.Content.Headers.ContentDisposition.FileName);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var html = await response.Content.ReadAsStringAsync();
        Assert.StartsWith("<!doctype html>", html);
        Assert.Contains("<style>", html);
        Assert.Contains("All matching rows", html);
        Assert.Contains("alice-two", html);
        Assert.Contains("alice-three", html);
        Assert.DoesNotContain("alice-one", html);
        Assert.DoesNotContain("bob-secret", html);
        Assert.Contains("&lt;safe&gt;", html);
        if (install)
        {
            await site.Options();
            var preview = await site.Preview();
            Assert.Equal(preview.GetProperty("html").GetString(), html);
        }
        var csv = await site.Client.PostAsJsonAsync("/api/download/orders/csv", state);
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        Assert.Equal("text/csv", csv.Content.Headers.ContentType!.MediaType);
        Assert.Equal(0, site.Gateway.Calls);
    }

    [Fact]
    public async Task A_printed_report_is_in_the_readers_language()
    {
        await using var site = await Site.Start(install: true);
        await site.Options();
        site.Client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("fr-CA");
        var html = (await site.Preview()).GetProperty("html").GetString()!;
        Assert.Contains("<html lang=\"fr-CA\">", html);
        Assert.DoesNotContain("All matching rows", html);
    }

    [Fact]
    public async Task Html_download_enforces_export_access_and_limits_without_returning_partial_files()
    {
        await using var site = await Site.Start(false);
        var state = JsonSerializer.SerializeToElement(site.Request("all")).GetProperty("document");
        Assert.Equal(HttpStatusCode.Forbidden, (await site.Client.PostAsJsonAsync("/api/download/locked/html", state)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await site.Client.PostAsJsonAsync("/api/download/capped/html", state)).StatusCode);
        site.Allow = false;
        Assert.Equal(HttpStatusCode.Forbidden, (await site.Client.PostAsJsonAsync("/api/download/orders/html", state)).StatusCode);
        Assert.Equal(0, site.Gateway.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Missing_gateway_or_empty_configurations_offer_no_print_destinations(bool install)
    {
        await using var site = await Site.Start(install);
        site.Gateway.Destinations.Clear();
        var options = await site.Options();
        Assert.Empty(options.GetProperty("destinations").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, options.GetProperty("antiforgeryToken").ValueKind);
    }

    [Fact]
    public async Task Preview_requeries_authorized_rows_and_submits_the_exact_snapshot_only_once()
    {
        await using var site = await Site.Start();
        var options = await site.Options();
        Assert.Equal(2, options.GetProperty("destinations").GetArrayLength());
        Assert.DoesNotContain("apiKey", options.ToString());
        var preview = await site.Preview();
        var html = preview.GetProperty("html").GetString()!;
        Assert.Equal(2, preview.GetProperty("rows").GetInt32());
        Assert.DoesNotContain("bob-secret", html);
        Assert.DoesNotContain("alice-one", html);
        Assert.Contains("&lt;safe&gt;", html);
        Assert.True(html.IndexOf("alice-three", StringComparison.Ordinal) < html.IndexOf("alice-two", StringComparison.Ordinal));
        var submits = await Task.WhenAll(site.Submit(preview), site.Submit(preview));
        Assert.Single(submits, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(submits, r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(1, site.Gateway.Calls);
        Assert.Equal(html, site.Gateway.Last!.Html);
        Assert.False(site.Gateway.Last.Options!.JavaScript);
        var receipt = await Read(submits.Single(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal("submitted", receipt.GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_print_uses_the_site_time_zone_when_one_is_set()
    {
        await using var site = await Site.Start(true, ("AppBlocks:TimeZone", "America/Edmonton"));
        // The dialog's options come first, as a page asks for them before it prints.
        await site.Options();
        var response = await site.Client.PostAsJsonAsync("/api/reports/orders/print/preview", site.Request("all", "A4"));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await site.Submit(await Read(response))).StatusCode);
        Assert.Equal("America/Edmonton", site.Gateway.Last!.Options!.TimeZone);
    }

    [Theory]
    // With the server's offset, the cutoff is on the report zone's clock, whether or not this host knows the zone's name or its current rules.
    [InlineData("America/Edmonton", -360, "2026-12-15 12:30", "America/Edmonton")]
    [InlineData("Alberta Standard Time", -360, "2026-12-15 12:30", "Alberta Standard Time")]
    // Without it, a zone this host finds converts the cutoff.
    [InlineData("America/Regina", null, "2026-12-15 12:30", "America/Regina")]
    // A zone it cannot find leaves the cutoff in UTC, and the label says UTC rather than the zone's name.
    [InlineData("Nowhere Standard Time", null, "2026-12-15 18:30", "UTC")]
    [InlineData("", -360, "2026-12-15 18:30", "UTC")]
    // An offset no zone has is ignored.
    [InlineData("America/Regina", 2000, "2026-12-15 12:30", "America/Regina")]
    [InlineData("Nowhere Standard Time", 2000, "2026-12-15 18:30", "UTC")]
    public void A_printed_cutoff_is_labeled_with_the_zone_whose_clock_it_shows(string timeZone, int? offsetMinutes, string time, string zone)
    {
        var cutoff = DateTimeOffset.Parse("2026-12-15T18:30:00Z", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal((time, zone), ReportPrintEndpoints.CutoffTime(cutoff, timeZone, offsetMinutes));
    }

    [Fact]
    public async Task A_printed_report_states_its_parameters_and_cutoff_and_prints_at_the_cutoff_of_its_preview()
    {
        await using var site = await Site.Start();
        await site.Options();
        async Task<JsonElement> Preview(object document)
        {
            var response = await site.Client.PostAsJsonAsync("/api/reports/params/print/preview", new { destinationId = site.Gateway.Destinations[0].Id, scope = "all", pageSize = "A4", landscape = false, document });
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            return await Read(response);
        }
        // The dialog posts the report's document, which after a query carries the resolved values and cutoff.
        var stated = await Preview(new { parameters = new { owner = "alice", period = new { from = "2026-11-01", to = "2026-11-30" } }, asOf = "2026-11-20T18:30:00Z" });
        var html = stated.GetProperty("html").GetString()!;
        // A choice by its label rather than its code, the period's dates, nothing for a parameter without a value, and the cutoff in the
        // report's zone, one whose rules do not change.
        Assert.Contains("<p class=\"report-meta\">Owner: Alice Smith · Office dates: 2026-11-01 to 2026-11-30 · Data through 2026-11-20 12:30 (America/Regina)</p></header>", WebUtility.HtmlDecode(html));
        Assert.DoesNotContain("Note:", html);
        Assert.DoesNotContain("bob-secret", html);
        Task<HttpResponseMessage> Submit(JsonElement preview) => site.Client.PostAsJsonAsync("/api/reports/params/print/submit", new { token = preview.GetProperty("token").GetString() });
        Assert.Equal(HttpStatusCode.OK, (await Submit(stated)).StatusCode);
        // Without a cutoff, the preview takes one, and the print runs at it: its rows, the cutoff among them, match the preview's.
        var fresh = await Preview(new { parameters = new { period = new { from = "2026-11-01", to = "2026-11-30" } } });
        await Task.Delay(1100);
        Assert.Equal(HttpStatusCode.OK, (await Submit(fresh)).StatusCode);
        Assert.Equal(fresh.GetProperty("html").GetString(), site.Gateway.Last!.Html);
        // The line is in the reader's language.
        site.Client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("fr-CA");
        Assert.Contains("Owner : Alice Smith · Office dates : 2026-11-01 au 2026-11-30 · Données en date du 2026-11-20 12:30 (America/Regina)",
            WebUtility.HtmlDecode((await Preview(new { parameters = new { owner = "alice", period = new { from = "2026-11-01", to = "2026-11-30" } }, asOf = "2026-11-20T18:30:00Z" })).GetProperty("html").GetString()));
    }

    [Fact]
    public async Task The_dialog_offers_the_configured_papers_and_a_print_may_name_any_paper_documents_accept()
    {
        await using (var defaults = await Site.Start())
            Assert.Equal(["A4", "Letter", "Legal"], (await defaults.Options()).GetProperty("paperSizes").EnumerateArray().Select(p => p.GetString()));
        await using var site = await Site.Start(true, (ReportPrintEndpoints.PaperSizesSetting + ":0", "tabloid"), (ReportPrintEndpoints.PaperSizesSetting + ":1", "A3"),
            (ReportPrintEndpoints.PaperSizesSetting + ":2", "Folio"));
        Assert.Equal(["Tabloid", "A3"], (await site.Options()).GetProperty("paperSizes").EnumerateArray().Select(p => p.GetString()));
        // A paper the report library does not lay out keeps its layout and takes that paper's size.
        foreach (var (paper, landscape, css) in new[] { ("Tabloid", true, "@page{size:17in 11in;"), ("a5", false, "@page{size:A5 portrait;") })
        {
            var response = await site.Client.PostAsJsonAsync("/api/reports/orders/print/preview", site.Request("all", paper, landscape));
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            var preview = await Read(response);
            Assert.Contains(css, preview.GetProperty("html").GetString());
            Assert.Equal(HttpStatusCode.OK, (await site.Submit(preview)).StatusCode);
            Assert.Equal(paper.ToUpperInvariant(), site.Gateway.Last!.Options!.PageSize!.Name!.ToUpperInvariant());
            Assert.Equal(AurorisNet.AppBlocks.DocumentOutput.DocumentRenderOptions.ServerTimeZone, site.Gateway.Last.Options.TimeZone);
            Assert.False(string.IsNullOrEmpty(site.Gateway.Last.Options.Locale));
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await site.Client.PostAsJsonAsync("/api/reports/orders/print/preview", site.Request("all", "Folio"))).StatusCode);
    }

    [Fact]
    public void The_print_dialog_takes_its_colours_from_the_site_tokens()
    {
        var css = File.ReadAllText(Path.Combine(Root(), "plugins/InteractiveReports/src/wwwroot/App_Plugins/ApplicationBlocks/report-print.css"));
        // Every colour is the fallback of an --app-* token, so a themed site themes the dialog.
        var bare = System.Text.RegularExpressions.Regex.Replace(css, @"var\(--app-[a-z0-9-]+,[^()]*(\([^()]*\))?[^()]*\)", "");
        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b", bare.Replace("background:#fff}", "}"));
        foreach (var token in new[] { "--app-accent", "--app-text", "--app-border", "--app-surface", "--app-muted", "--app-radius" }) Assert.Contains(token, css);
    }

    private static string Root([System.Runtime.CompilerServices.CallerFilePath] string source = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../../.."));

    [Fact]
    public async Task Page_scope_keeps_paging_and_post_requires_antiforgery()
    {
        await using var site = await Site.Start();
        var missingToken = await site.Client.PostAsJsonAsync("/api/reports/orders/print/preview", site.Request("page"));
        Assert.Equal(HttpStatusCode.BadRequest, missingToken.StatusCode);
        await site.Options();
        var preview = await site.Preview("page");
        Assert.Equal(1, preview.GetProperty("rows").GetInt32());
        Assert.Contains("alice-two", preview.GetProperty("html").GetString());
        Assert.DoesNotContain("alice-three", preview.GetProperty("html").GetString());
        site.Client.DefaultRequestHeaders.Remove("X-User");
        Assert.Equal(HttpStatusCode.Unauthorized, (await site.Client.GetAsync("/api/reports/orders/print/options")).StatusCode);
        Assert.Equal(0, site.Gateway.Calls);
    }

    [Fact]
    public async Task Changed_access_data_or_destination_prevents_submission()
    {
        await using var site = await Site.Start();
        await site.Options();
        var preview = await site.Preview();
        site.Allow = false;
        Assert.Equal(HttpStatusCode.Forbidden, (await site.Submit(preview)).StatusCode);
        site.Allow = true;
        site.Gateway.Destinations[0] = site.Gateway.Destinations[0] with { Printer = "Changed printer" };
        Assert.Equal(HttpStatusCode.Conflict, (await site.Submit(preview)).StatusCode);
        preview = await site.Preview();
        await site.Sql("UPDATE DATA SET NAME = 'changed after preview' WHERE ID = 2");
        Assert.Equal(HttpStatusCode.Conflict, (await site.Submit(preview)).StatusCode);
        Assert.Equal(0, site.Gateway.Calls);
    }

    [Fact]
    public async Task Tokens_cannot_be_used_by_another_user_and_truncation_does_not_print_partial_data()
    {
        await using var site = await Site.Start();
        await site.Options();
        var preview = await site.Preview();
        site.Client.DefaultRequestHeaders.Remove("X-User");
        site.Client.DefaultRequestHeaders.Add("X-User", "bob");
        await site.Options();
        Assert.Equal(HttpStatusCode.Conflict, (await site.Submit(preview)).StatusCode);
        site.Client.DefaultRequestHeaders.Remove("X-User");
        site.Client.DefaultRequestHeaders.Add("X-User", "alice");
        await site.Options();
        var capped = await site.Client.PostAsJsonAsync("/api/reports/capped/print/preview", site.Request("all"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, capped.StatusCode);
        Assert.Equal(0, site.Gateway.Calls);
    }

    [Fact]
    public async Task Uncertain_printer_failure_consumes_token_and_never_retries()
    {
        await using var site = await Site.Start();
        await site.Options();
        var preview = await site.Preview();
        site.Gateway.Fail = true;
        var response = await site.Submit(preview);
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.True((await Read(response)).GetProperty("mayHavePrinted").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, (await site.Submit(preview)).StatusCode);
        Assert.Equal(1, site.Gateway.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Files_stream_and_dispose_their_owner_with_explicit_html_fallback(bool fallback)
    {
        await using var site = await Site.Start();
        await site.Options();
        site.Gateway.File = true; site.Gateway.Fallback = fallback;
        var preview = await site.Preview();
        var response = await site.Submit(preview);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("test file", await response.Content.ReadAsStringAsync());
        Assert.Equal(fallback ? "true" : "false", response.Headers.GetValues("X-AppBlocks-Html-Fallback").Single());
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        // The client can read the last byte before the server disposes the file.
        Assert.True(SpinWait.SpinUntil(() => site.Gateway.Disposed, TimeSpan.FromSeconds(5)));
    }

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.Clone();
    }

    private sealed class Gateway : IDocumentOutputService, IDisposable
    {
        public readonly List<DocumentDestination> Destinations = [new(Guid.NewGuid(), "Office", DocumentOutputKind.Printer, "Office printer"), new(Guid.NewGuid(), "PDF", DocumentOutputKind.Pdf, null)];
        public int Calls;
        public bool Fail, File, Fallback, Disposed;
        public DocumentRequest? Last;
        public IReadOnlyList<DocumentDestination> GetDestinations() => Destinations;
        public Task<DocumentOutputResult> SubmitAsync(Guid configurationId, DocumentRequest document, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Calls); Last = document;
            if (Fail) throw new DocumentPrintException("Private upstream detail", true);
            return Task.FromResult<DocumentOutputResult>(File
                ? new DocumentFileResult(new MemoryStream("test file"u8.ToArray()), Fallback ? "text/html" : "application/pdf", Fallback ? "report.html" : "report.pdf", Fallback, this)
                : new DocumentPrintResult("job-123", "Office printer", 2));
        }
        public void Dispose() => Disposed = true;
    }

    private sealed class Site : IAsyncDisposable
    {
        public Gateway Gateway { get; } = new();
        public bool Allow = true;
        public HttpClient Client = null!;
        private WebApplication app = null!;
        private SqliteConnection database = null!;
        public static async Task<Site> Start(bool install = true, params (string Key, string? Value)[] settings)
        {
            var site = new Site();
            var cs = $"Data Source=print-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False";
            site.database = new SqliteConnection(cs); await site.database.OpenAsync();
            await site.Sql("CREATE TABLE DATA (ID INTEGER, NAME TEXT, OWNER TEXT); INSERT INTO DATA VALUES (1,'alice-one','alice'),(2,'alice-two','alice'),(3,'alice-three','alice'),(4,'bob-secret','bob');");
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
            builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://127.0.0.1:0");
            var config = new Dictionary<string, string?>();
            foreach (var name in new[] { "orders", "capped", "locked" })
            {
                config[$"InteractiveReport:Reports:{name}:Connection"] = "data";
                config[$"InteractiveReport:Reports:{name}:Dialect"] = "Sqlite";
                config[$"InteractiveReport:Reports:{name}:Sql"] = "SELECT ID, NAME, OWNER FROM DATA WHERE {{RowRestriction}}";
                config[$"InteractiveReport:Reports:{name}:Authorization:AllowAnonymous"] = "true";
            }
            config["InteractiveReport:Reports:capped:MaxRows"] = "1";
            config["InteractiveReport:Reports:capped:MaxPageSize"] = "1";
            config["InteractiveReport:Reports:capped:DefaultPageSize"] = "1";
            config["InteractiveReport:Reports:locked:Features:0"] = "search";
            foreach (var (key, value) in settings) config[key] = value;
            builder.Configuration.AddInMemoryCollection(config);
            // A report with parameters: a choice of owner, a period, and the cutoff read back as a column, so a print that ran at
            // another cutoff would not match its preview.
            builder.Services.PostConfigure<InteractiveReportOptions>(options => options.Reports["params"] = new ReportDefinition {
                Name = "params", Title = "Owned rows", Connection = "data", Dialect = ReportDialect.Sqlite, TimeZone = "America/Regina",
                Sql = "SELECT ID, NAME, OWNER, @asOf AS CUTOFF FROM DATA WHERE {{RowRestriction}} AND (@owner IS NULL OR OWNER = @owner) AND @periodStart IS NOT NULL",
                Authorization = new ReportAuthorization { AllowAnonymous = true },
                Parameters = new() {
                    ["owner"] = new ReportParameterSpec { Type = ReportParameterType.Text, Label = "Owner", Choices = [new() { Value = "alice", Label = "Alice Smith" }, new() { Value = "bob", Label = "Bob" }] },
                    ["period"] = new ReportParameterSpec { Type = ReportParameterType.Period, Label = "Office dates", Default = JsonSerializer.SerializeToElement("thisMonth") },
                    ["note"] = new ReportParameterSpec { Type = ReportParameterType.Text, Label = "Note" },
                },
            });
            builder.Services.AddAppBlocksTranslations(typeof(AppBlocksText).Assembly);
            builder.Services.AddAppBlocksTranslations(typeof(InteractiveReportsExtensions).Assembly);
            builder.Services.AddSingleton<AppBlocksTranslations>();
            builder.Services.AddSingleton<IAppBlocksTextSource, ShippedTextSource>();
            builder.Services.AddScoped<AppBlocksText>();
            // As AddAppBlocks registers it, so AppBlocks:TimeZone reaches a print as on a site.
            builder.Services.AddSingleton<SiteTimeZoneStore>();
            builder.Services.AddInteractiveReports(builder.Configuration).AddConnection("data", _ => new SqliteConnection(cs))
                .UseAuthorization((_, _) => ValueTask.FromResult(site.Allow))
                .UseRowRestrictions((request, _) => ValueTask.FromResult(RowRestriction.Where("OWNER = ?", request.UserId)));
            builder.Services.AddAntiforgery(o => o.HeaderName = "RequestVerificationToken");
            builder.Services.AddSingleton<ReportPrintPreviews>();
            builder.Services.AddInteractiveReportFileDownload();
            if (install) builder.Services.AddSingleton<IDocumentOutputService>(site.Gateway);
            site.app = builder.Build();
            site.app.UseRequestLocalization("en", "fr-CA");
            site.app.Use(async (http, next) => {
                if (http.Request.Headers.TryGetValue("X-User", out var user))
                    http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.ToString())], "Test"));
                await next();
            });
            site.app.MapReportPrinting("/api/reports");
            site.app.MapInteractiveReportFileDownload("/api/download");
            await site.app.StartAsync();
            site.Client = new HttpClient(new HttpClientHandler { CookieContainer = new() }) {
                BaseAddress = new Uri(site.app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()),
            };
            site.Client.DefaultRequestHeaders.Add("X-User", "alice"); return site;
        }
        public async Task Sql(string sql) { await using var command = database.CreateCommand(); command.CommandText = sql; await command.ExecuteNonQueryAsync(); }
        public async Task<JsonElement> Options()
        {
            var response = await Client.GetAsync("/api/reports/orders/print/options");
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            var result = await Read(response);
            Client.DefaultRequestHeaders.Remove("RequestVerificationToken");
            if (result.GetProperty("antiforgeryToken").GetString() is { } token) Client.DefaultRequestHeaders.Add("RequestVerificationToken", token);
            return result;
        }
        public object Request(string scope, string pageSize = "A4", bool landscape = false) => new {
            destinationId = Gateway.Destinations[0].Id, scope, pageSize, landscape,
            document = new { page = new { index = 2, size = 1 }, activeTable = "base", tables = new Dictionary<string, object> {
                ["base"] = new { from = "definition", composables = new object[] {
                    new { kind = "filter", filters = new[] { new { expr = "ID > 1" } } },
                    new { kind = "sort", sorts = new[] { new { col = "ID", dir = "desc" } } },
                    new { kind = "select", columns = new[] { "NAME", "ID" } },
                    new { kind = "labels", labels = new { NAME = "Name <safe>" } },
                } },
            } },
        };
        public async Task<JsonElement> Preview(string scope = "all")
        {
            var response = await Client.PostAsJsonAsync("/api/reports/orders/print/preview", Request(scope));
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync()); return await Read(response);
        }
        public Task<HttpResponseMessage> Submit(JsonElement preview) => Client.PostAsJsonAsync("/api/reports/orders/print/submit", new { token = preview.GetProperty("token").GetString() });
        public async ValueTask DisposeAsync() { Client.Dispose(); await app.StopAsync(); await app.DisposeAsync(); await database.DisposeAsync(); }
    }
}
