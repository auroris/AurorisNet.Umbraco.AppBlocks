using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Umbraco.Cms.Core.Services;
using AurorisNet.AppBlocks.Forms;
using AurorisNet.AppBlocks.Blocks;

namespace AurorisNet.AppBlocks.Tests;

public sealed class FormsTests
{
    [Fact]
    public async Task Page_policies_preserve_the_hosts_existing_policy_provider()
    {
        var original = new TestPolicyProvider();
        var wrapper = new AppPagePolicyProvider(original);
        Assert.Same(original.Policy, await wrapper.GetPolicyAsync("existing-dynamic-policy"));
        Assert.Same(original.Policy, await wrapper.GetDefaultPolicyAsync());
        var page = Guid.NewGuid();
        var combined = await wrapper.GetPolicyAsync(AppPagePolicyProvider.Name(page, "existing-dynamic-policy"));
        Assert.Contains(combined!.Requirements, r => r is AppPageRequirement p && p.PageKey == page);
        Assert.All(original.Policy.Requirements, r => Assert.Contains(r, combined.Requirements));
        // A source policy's name may hold the separator and other reserved characters.
        var reserved = await wrapper.GetPolicyAsync(AppPagePolicyProvider.Name(page, "host:orders/read all"));
        Assert.All(original.Policy.Requirements, r => Assert.Contains(r, reserved!.Requirements));
    }

    [Fact]
    public async Task A_page_policy_stands_alone_without_a_source_policy_and_is_none_when_its_name_or_its_source_policy_is_unknown()
    {
        var original = new TestPolicyProvider();
        var wrapper = new AppPagePolicyProvider(original);
        var page = Guid.NewGuid();
        var alone = await wrapper.GetPolicyAsync(AppPagePolicyProvider.Name(page, null));
        Assert.Contains(alone!.Requirements, r => r is AppPageRequirement p && p.PageKey == page);
        Assert.All(original.Policy.Requirements, r => Assert.DoesNotContain(r, alone.Requirements));
        // A source policy the host no longer has must not leave the page boundary as the only check.
        Assert.Null(await wrapper.GetPolicyAsync(AppPagePolicyProvider.Name(page, "removed-policy")));
        // A name with the prefix that names no page is no policy.
        Assert.Null(await wrapper.GetPolicyAsync("AppBlocksPage:" + page.ToString("N")));
        Assert.Null(await wrapper.GetPolicyAsync("AppBlocksPage:" + page.ToString("D") + ":existing-dynamic-policy"));
        Assert.Null(await wrapper.GetPolicyAsync("AppBlocksPage:existing-dynamic-policy"));
        Assert.Null(await wrapper.GetPolicyAsync("AppBlocksPage::existing-dynamic-policy"));
    }

    private sealed class TestPolicyProvider : IAuthorizationPolicyProvider
    {
        public AuthorizationPolicy Policy { get; } = new AuthorizationPolicyBuilder().RequireClaim("host-permission").Build();
        public Task<AuthorizationPolicy?> GetPolicyAsync(string name) => Task.FromResult<AuthorizationPolicy?>(name is "existing-dynamic-policy" or "host:orders/read all" ? Policy : null);
        public Task<AuthorizationPolicy> GetDefaultPolicyAsync() => Task.FromResult(Policy);
        public Task<AuthorizationPolicy?> GetFallbackPolicyAsync() => Task.FromResult<AuthorizationPolicy?>(null);
    }

    [Fact]
    public void Instance_names_distinguish_copied_pages_and_blocks()
    {
        var page = Guid.NewGuid(); var block = Guid.NewGuid();
        var name = AppBlockContent.BlockName(page, block);
        Assert.True(AppBlockContent.ParseBlockName(name, out var parsedPage, out var parsedBlock));
        Assert.Equal(page, parsedPage); Assert.Equal(block, parsedBlock);
        Assert.NotEqual(name, AppBlockContent.BlockName(Guid.NewGuid(), block));
        Assert.False(AppBlockContent.ParseBlockName("page-orders", out _, out _));
    }
}

/// <summary>What the form endpoints answer for themselves, around whatever the class decides.</summary>
[Collection("Standalone Umbraco")]
public sealed class FormEndpointHttpTests
{
    [Fact]
    public async Task A_form_serves_its_class_and_reports_a_lost_field_only_to_the_administrator()
    {
        var notes = new DeletingResource();
        var log = new CapturedLog();
        using var loggers = LoggerFactory.Create(logging => logging.AddProvider(log));
        await using var site = await BlockSite.BootAsync(configure: builder => {
            builder.Services.AddSingleton<IFormResource>(notes);
            builder.Services.AddSingleton(loggers.CreateLogger<FormResourceRegistry>());
        });
        await site.PublishAsync();
        Guid pageKey, formKey;
        using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentService>();
            var blocks = BlockPages.Empty();
            var form = BlockPages.FormBlock(blocks, notes.Alias, [BlockPages.Add(blocks, "appText", ("field", "title"))], []);
            formKey = Guid.Parse(form["contentKey"]!.GetValue<string>());
            BlockPages.Layout(blocks).Add(form);
            var page = contents.Create("Notes", contents.GetById(BlockSite.FormPageKey)!.ParentId, BlockSite.PageAlias);
            page.SetValue(BlockSite.BodyAlias, blocks.ToJsonString());
#pragma warning disable CS0618
            Assert.True(contents.Save(page).Success);
            Assert.True(contents.Publish(page, ["*"]).Success);
#pragma warning restore CS0618
            pageKey = page.Key;
        }
        await site.WaitForPublishedAsync(pageKey);
        using var client = await site.SignInMemberAsync(site.CreateMember("notes.member", "notes.member@example.invalid", "Notes member"));
        var api = $"/api/forms/{pageKey}/{formKey}";
        var state = await client.GetFromJsonAsync<JsonElement>(api + "?id=1");
        HttpRequestMessage Delete(HttpContent content)
        {
            var request = new HttpRequestMessage(HttpMethod.Delete, api + "/1?id=1") { Content = content };
            request.Headers.Add("RequestVerificationToken", state.GetProperty("antiforgeryToken").GetString());
            return request;
        }

        // The runtime reads only an empty answer as "the record is gone and the form goes back".
        using (var deleted = await client.SendAsync(Delete(JsonContent.Create(new {
            values = new { }, definitionVersion = state.GetProperty("definitionVersion").GetString(), checksum = (string?)null, submissionKey = Guid.NewGuid().ToString(),
        }))))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            Assert.Empty(await deleted.Content.ReadAsByteArrayAsync());
        }
        Assert.Equal(1, notes.Deletes);
        // As the bound POST and PUT answer a body of another type, before the class is asked.
        using (var text = await client.SendAsync(Delete(new StringContent("not json", System.Text.Encoding.UTF8, "text/plain"))))
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, text.StatusCode);
        Assert.Equal(1, notes.Deletes);

        // A key may hold a slash or a space, as a file number can. The class is asked for the record under its real key.
        foreach (var key in new[] { "1000-1/2", "a b/c%" })
        {
            var forms = new AurorisNet.AppBlocks.Testing.FormsClient(client, site.PathBase, pageKey, formKey);
            (await forms.LoadAsync(key)).EnsureSuccess();
            (await forms.UpdateAsync(key, null, new { title = "Changed" })).EnsureSuccess();
            Assert.Equal(key, notes.LastKey);
            notes.LastKey = null;
            using var removed = await forms.DeleteAsync(key, null);
            Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
            Assert.Equal(key, notes.LastKey);
        }

        // The class changed after publication. The page still binds its former title field.
        notes.Fields = [];
        const string reason = "The form selects 'notes.deleting', which has no field 'title'.";
        using var visitor = site.CreateClient();
        using var administrator = await site.SignInAsAdministratorAsync();
        using var publicPage = await site.GetPageAsync(visitor, "/notes/");
        var publicHtml = WebUtility.HtmlDecode(await publicPage.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, publicPage.StatusCode);
        Assert.Contains("This form has an invalid resource or field configuration.", publicHtml);
        Assert.DoesNotContain(reason, publicHtml);
        using var adminPage = await site.GetPageAsync(administrator, "/notes/");
        Assert.Contains(reason, WebUtility.HtmlDecode(await adminPage.Content.ReadAsStringAsync()));
        Assert.True(adminPage.Headers.CacheControl?.NoStore);
        using var invalid = await visitor.GetAsync(api);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        Assert.DoesNotContain(reason, await invalid.Content.ReadAsStringAsync());
        using var unknown = await visitor.GetAsync($"/api/forms/{pageKey}/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknown.StatusCode);
        Assert.Contains(reason, Assert.Single(log.Entries, entry => entry.Level == LogLevel.Warning).Message);
    }

    /// <summary>A class whose delete reports success the way a class written to the old examples does: 200 and no record.</summary>
    private sealed class DeletingResource : IFormResource
    {
        public int Deletes { get; private set; }
        public string? LastKey { get; set; }
        public string Alias => "notes.deleting";
        public string ContractVersion => "1";
        public IReadOnlyList<FormField> Fields { get; set; } = [new("title", "Title", "text")];
        private static Task<FormResult> Record(string? key) => Task.FromResult(FormResult.Ok(new(key, null, new Dictionary<string, object?> { ["title"] = "Note" }, new(Update: true, Delete: true))));
        public Task<FormResult> InitializeAsync(FormExecutionContext context, CancellationToken ct) => Record(null);
        public Task<FormResult> LoadAsync(string key, FormExecutionContext context, CancellationToken ct) => Record(key);
        public Task<FormResult> CreateAsync(JsonElement input, FormExecutionContext context, CancellationToken ct) => Record("1");
        public Task<FormResult> UpdateAsync(string key, JsonElement input, string? checksum, FormExecutionContext context, CancellationToken ct) { LastKey = key; return Record(key); }
        public Task<FormResult> DeleteAsync(string key, string? checksum, FormExecutionContext context, CancellationToken ct) { Deletes++; LastKey = key; return Task.FromResult(new FormResult(200)); }
    }
}
