using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AurorisNet.AppBlocks.AccountPickers;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Forms;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>
/// A picker a site writes for its own directory. Unlike the Umbraco picker it maps a directory attribute to a form field, and that
/// field is the server's: what the browser posts for it never reaches the record.
/// </summary>
[Collection("Standalone Umbraco")]
public sealed class CustomAccountPickerHttpTests
{
    /// <summary>
    /// The site's block, standing on the shipped block's element type so the test needs none of its own. It writes the directory's
    /// <c>mail</c> attribute to the form's <c>item</c> field, in capitals without spaces, and allows manual entry where the label says so.
    /// </summary>
    private sealed class DirectoryPickerBlock : AccountPickerBlock
    {
        public override string Alias => UmbracoAccountPickerBlock.AliasName;
        public override AccountPickerSettings ReadSettings(Func<string, string> value) => new DirectorySettings {
            IdentityField = value("identityField"), FieldMappings = new(StringComparer.OrdinalIgnoreCase) { ["mail"] = "item" },
            CompactUpperFields = ["item"], AllowManualEntry = value("label") == "Manual",
        };
    }

    private sealed record DirectorySettings : AccountPickerSettings, IAccountPickerScope;

    /// <summary>The directory behind the picker: two people by key, and a switch that takes it offline.</summary>
    private sealed class StaffDirectory : IAccountPickerProvider
    {
        public Dictionary<string, AccountPickerItem> People { get; } = new(StringComparer.OrdinalIgnoreCase) {
            ["ada"] = new("ada", "Ada Lovelace", "Engineering", new Dictionary<string, string?> { ["mail"] = "Ada Lovelace@Example.org" }),
            ["grace"] = new("grace", "Grace Hopper", "Navy", new Dictionary<string, string?> { ["mail"] = null }),
        };
        public bool Offline { get; set; }
        /// <summary>The keys resolved for a save, which is the only time a submission comes with the key.</summary>
        public List<string> ResolvedForSave { get; } = [];

        public Task<AccountPickerSearch> SearchAsync(IAccountPickerScope scope, string? query, CancellationToken ct)
        {
            Assert.IsType<DirectorySettings>(scope);
            if (Offline) throw new AccountPickerException("The staff directory is not answering.", unavailable: true);
            return Task.FromResult(new AccountPickerSearch(People.Values.Where(person => person.DisplayName.Contains(query ?? "", StringComparison.OrdinalIgnoreCase)).ToArray()));
        }

        public Task<AccountPickerSelection?> ResolveAsync(IAccountPickerScope scope, string key, FormExecutionContext? submission, CancellationToken ct)
        {
            Assert.IsType<DirectorySettings>(scope);
            if (submission is not null) ResolvedForSave.Add(key);
            if (Offline) throw new AccountPickerException("The staff directory is not answering.", unavailable: true);
            // As a directory that finds an account under any letter case and answers with the key as it stores it.
            return Task.FromResult(People.TryGetValue(key, out var person) ? new AccountPickerSelection(person) : null);
        }
    }

    [Fact]
    public async Task A_mapped_field_comes_from_the_pickers_provider_and_never_from_the_browser()
    {
        var directory = new StaffDirectory();
        await using var site = await BlockSite.BootAsync(configure: builder =>
        {
            var services = builder.Services;
            services.Remove(services.Single(service => service.ServiceType == typeof(IAppBlockPlugin) && service.ImplementationType == typeof(UmbracoAccountPickerBlock)));
            services.Remove(services.Single(service => service.ServiceType == typeof(IAccountPickerProvider) && service.IsKeyedService
                && Equals(service.ServiceKey, UmbracoAccountPickerBlock.AliasName)));
            services.AddScoped<IAppBlockPlugin, DirectoryPickerBlock>();
            services.AddKeyedSingleton<IAccountPickerProvider>(UmbracoAccountPickerBlock.AliasName, directory);
        });
        await site.PublishAsync();
        var member = site.CreateMember("directory.reader", "reader@example.invalid", "Directory Reader");
        var content = BlockPages.Empty();
        (Guid Form, Guid Picker) Add(string label)
        {
            var picker = BlockPages.Add(content, UmbracoAccountPickerBlock.AliasName, ("identityField", "notes"), ("label", label));
            var form = BlockPages.FormBlock(content, "orders.lines", [picker,
                BlockPages.Add(content, "appText", ("field", "notes")), BlockPages.Add(content, "appText", ("field", "item"))], []);
            BlockPages.Layout(content).Add(form);
            return (Guid.Parse(form["contentKey"]!.ToString()), Guid.Parse(picker["contentKey"]!.ToString()));
        }
        var chosen = Add("Find staff");
        var manual = Add("Manual");
        using var scope = site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentService>();
#pragma warning disable CS0618
        var page = contents.GetById(BlockSite.FormPageKey)!;
        page.SetValue(BlockSite.BodyAlias, content.ToJsonString());
        Assert.True(contents.Save(page).Success);
        var published = contents.Publish(page, ["*"]);
        Assert.True(published.Success, string.Join(" ", published.EventMessages?.GetAll().Select(m => m.Message) ?? []));
#pragma warning restore CS0618
        using var client = await site.SignInMemberAsync(member);
        var url = $"/api/account-picker/{page.Key}/{chosen.Picker}";

        // The search is the provider's, attributes and all.
        var found = Assert.Single((await client.GetFromJsonAsync<JsonElement>(url + "?s=Lovelace")).GetProperty("items").EnumerateArray());
        Assert.Equal(("ada", "Ada Lovelace@Example.org"), (found.GetProperty("key").GetString(), found.GetProperty("attributes").GetProperty("mail").GetString()));

        // A new selection: the mapped field is the directory's value, in the field's one spelling, whatever the browser posted for it.
        var form = new FormsClient(client, "", page.Key, chosen.Form);
        var row = await form.LoadAsync("1");
        Assert.True(row.IsSuccess, row.Body.ToString());
        var saved = await form.UpdateAsync("1", row.RecordChecksum, new { notes = "ada", item = "forged@evil.example" });
        Assert.True(saved.IsSuccess, saved.Body.ToString());
        Assert.Equal(("ada", "ADALOVELACE@EXAMPLE.ORG"), (saved.Values.GetProperty("notes").GetString(), saved.Values.GetProperty("item").GetString()));
        Assert.Equal(["ada"], directory.ResolvedForSave);

        // The same selection saved again keeps what the record holds: the directory is not asked, and the browser's value is still not taken.
        directory.People["ada"] = directory.People["ada"] with { Attributes = new Dictionary<string, string?> { ["mail"] = "changed@example.org" } };
        var again = await form.UpdateAsync("1", saved.RecordChecksum, new { notes = "ada", item = "forged@evil.example" });
        Assert.True(again.IsSuccess, again.Body.ToString());
        Assert.Equal("ADALOVELACE@EXAMPLE.ORG", again.Values.GetProperty("item").GetString());
        Assert.Equal(["ada"], directory.ResolvedForSave);

        // With the directory offline the stored selection still saves, a new one does not, and the lookup says the directory is unavailable.
        directory.Offline = true;
        var offline = await form.UpdateAsync("1", again.RecordChecksum, new { notes = "ada", item = "forged@evil.example" });
        Assert.True(offline.IsSuccess, offline.Body.ToString());
        Assert.Equal("ADALOVELACE@EXAMPLE.ORG", offline.Values.GetProperty("item").GetString());
        var changedOffline = await form.UpdateAsync("1", offline.RecordChecksum, new { notes = "grace", item = "forged@evil.example" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, changedOffline.Response.StatusCode);
        Assert.Equal("The staff directory is not answering.", changedOffline.Errors.GetProperty("notes")[0].GetString());
        foreach (var query in new[] { "?s=Lovelace", "?key=ada" })
        {
            using var unavailable = await client.GetAsync(url + query);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
            Assert.Equal("The staff directory is not answering.", (await unavailable.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
        }
        directory.Offline = false;

        // A key the directory does not have, and one it has under another spelling, are refused, and the record keeps its values.
        foreach (var key in new[] { "nobody", "ADA", "Grace" })
        {
            var refused = await form.UpdateAsync("1", offline.RecordChecksum, new { notes = key, item = "forged@evil.example" });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.Response.StatusCode);
            Assert.Equal("This selection is no longer available in this picker.", refused.Errors.GetProperty("notes")[0].GetString());
        }
        // A selection without the mapped attribute clears the field, which this form requires, so the browser's value does not fill the gap.
        var blank = await form.UpdateAsync("1", offline.RecordChecksum, new { notes = "grace", item = "forged@evil.example" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, blank.Response.StatusCode);
        Assert.Equal("A value is required.", blank.Errors.GetProperty("item")[0].GetString());
        // Clearing the selection clears the mapped field with it.
        var cleared = await form.UpdateAsync("1", offline.RecordChecksum, new { notes = (string?)null, item = "forged@evil.example" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, cleared.Response.StatusCode);
        Assert.Equal("A value is required.", cleared.Errors.GetProperty("item")[0].GetString());
        var kept = await form.LoadAsync("1");
        Assert.Equal(("ada", "ADALOVELACE@EXAMPLE.ORG"), (kept.Values.GetProperty("notes").GetString(), kept.Values.GetProperty("item").GetString()));

        // Only a picker that allows manual entry takes the browser's value, with no selection, and still in the field's one spelling.
        var byHand = new FormsClient(client, "", page.Key, manual.Form);
        row = await byHand.LoadAsync("2");
        Assert.True(row.IsSuccess, row.Body.ToString());
        var typed = await byHand.UpdateAsync("2", row.RecordChecksum, new { notes = (string?)null, item = "typed by hand" });
        Assert.True(typed.IsSuccess, typed.Body.ToString());
        Assert.Equal(JsonValueKind.Null, typed.Values.GetProperty("notes").ValueKind);
        Assert.Equal("TYPEDBYHAND", typed.Values.GetProperty("item").GetString());
        var picked = await byHand.UpdateAsync("2", typed.RecordChecksum, new { notes = "ada", item = "typed by hand" });
        Assert.True(picked.IsSuccess, picked.Body.ToString());
        Assert.Equal("CHANGED@EXAMPLE.ORG", picked.Values.GetProperty("item").GetString());
    }
}
