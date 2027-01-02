using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.InteractiveReports.Blocks;

namespace AurorisNet.AppBlocks.InteractiveReports.Tests;

[Trait("Category", "Site")]
public sealed class DemoHttpTests
{
    private static Guid Key(string name) => BlockDefinitionKeys.Key("standalone-demo:" + name);
    private static Uri Address => new(Environment.GetEnvironmentVariable("APPBLOCKS_DEMO_URL") ?? "http://localhost:5079");

    [Fact(Explicit = true)]
    public async Task Native_blocks_work_on_arbitrary_page_properties_with_block_owned_reports_and_page_authorization()
    {
        Assert.False(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("APPBLOCKS_DEMO_SETTINGS")), "Start the seeded demo and set APPBLOCKS_DEMO_SETTINGS to its local settings file.");
        Assert.True(Address.IsLoopback, "The demo acceptance test only runs against a local site.");
        using var anonymous = new HttpClient { BaseAddress = Address };
        var html = await anonymous.GetStringAsync("/a-normal-content-page/");
        Assert.Contains("Native Block List", html); Assert.Contains("Native Block Grid", html);
        // The page has no Public Access, so its report is public; its form's class still asks for a sign-in.
        Assert.Contains("Sign in to use this form", html);
        Assert.Contains("data-app-report", html);
        var firstReport = ReportBlocks.Name(Key("page"), Key("main-report"));
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync($"/api/reports/{firstReport}/default")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await anonymous.GetAsync($"/api/forms/{Key("page")}/{Key("main-form")}?mainId=1")).StatusCode);
        using var client = await Administrator();
        var authenticated = await client.GetStringAsync("/a-normal-content-page/");
        Assert.Contains("data-app-form", authenticated); Assert.Contains("data-app-report", authenticated);
        Assert.DoesNotContain("invalid resource", authenticated);
        Assert.DoesNotContain("@apiQuery", authenticated);
        Assert.Contains("api-base=\"/api/reports\"", authenticated);
        Assert.Equal(1, authenticated.Split("/App_Plugins/ApplicationBlocks/reports.js", StringSplitOptions.None).Length - 1);
        foreach (var asset in new[] { "/api/reports/ui/ir.js", "/App_Plugins/ApplicationBlocks/reports.js", "/App_Plugins/ApplicationBlocks/report-state.js" })
            Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync(asset)).StatusCode);
        foreach (var prefix in new[] { "main", "side" }) {
            using var form = await client.GetAsync($"/api/forms/{Key("page")}/{Key(prefix + "-form")}?{prefix}Id=1");
            Assert.True(form.IsSuccessStatusCode, await form.Content.ReadAsStringAsync());
            Assert.Contains("A task from a normal content page", await form.Content.ReadAsStringAsync());
            using var report = await client.GetAsync($"/api/reports/{ReportBlocks.Name(Key("page"), Key(prefix + "-report"))}/default");
            var body = await report.Content.ReadAsStringAsync(); Assert.True(report.IsSuccessStatusCode, body);
            using var json = JsonDocument.Parse(body);
            Assert.Single(json.RootElement.GetProperty("result").GetProperty("rows").EnumerateArray());
            Assert.Contains("A task from a normal content page", body);
        }
        using var inventory = await client.GetAsync("/umbraco/management/api/v1/appblocks/forms");
        Assert.True(inventory.IsSuccessStatusCode, await inventory.Content.ReadAsStringAsync());
        using var forms = JsonDocument.Parse(await inventory.Content.ReadAsStringAsync());
        Assert.Equal(2, forms.RootElement.GetProperty("forms").EnumerateArray().Count(f => f.GetProperty("pageKey").GetGuid() == Key("page")));
        var sample = await client.GetStringAsync($"/umbraco/management/api/v1/appblocks/forms/{Key("page")}/{Key("main-form")}/sample");
        Assert.Contains("JsonPropertyName(\"title\")", sample);
        Assert.Contains("Business rules", await client.GetStringAsync("/umbraco/management/api/v1/appblocks/guide"));
    }

    private static async Task<HttpClient> Administrator()
    {
        using var settings = JsonDocument.Parse(await File.ReadAllTextAsync(Environment.GetEnvironmentVariable("APPBLOCKS_DEMO_SETTINGS")!));
        var unattended = settings.RootElement.GetProperty("Umbraco").GetProperty("CMS").GetProperty("Unattended");
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = Address };
        using var login = await client.PostAsJsonAsync("/umbraco/management/api/v1/security/back-office/login", new { username = unattended.GetProperty("UnattendedUserEmail").GetString(), password = unattended.GetProperty("UnattendedUserPassword").GetString() });
        Assert.True(login.IsSuccessStatusCode, "Demo administrator sign-in failed.");
        return client;
    }
}
