using System.Text.Json;
using System.Text.RegularExpressions;
using AurorisNet.AppBlocks.BasicFormComponents;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Forms;
using AurorisNet.AppBlocks.Setup;
using HtmlAgilityPack;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>
/// The basic field blocks inside a form, rendered as Block.cshtml rendered them before the pack: the form's frame around each block's
/// control, and a hidden field as a hidden input with no frame. ColorPickerTests, DisplayLinkTests and EmailLinkTests cover the
/// controls with their own scripts.
/// </summary>
[Collection("Standalone Umbraco")]
public sealed partial class BasicFieldRenderingTests
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    private static string Squash(string html) => Whitespace().Replace(html, " ");

    [Fact]
    public void The_pack_registers_each_block_with_its_view_and_ships_its_definitions()
    {
        Assert.Equal([AppBlocksAliases.AppText, AppBlocksAliases.AppTextArea, AppBlocksAliases.AppColor, AppBlocksAliases.AppNumber, AppBlocksAliases.AppDate,
            AppBlocksAliases.AppTime, AppBlocksAliases.AppDateTime, AppBlocksAliases.AppCheckbox, AppBlocksAliases.AppDisplay, AppBlocksAliases.AppEmailLink],
            BasicFormComponentsExtensions.Blocks.Select(block => block.Alias));
        Assert.All(BasicFormComponentsExtensions.Blocks, block => Assert.False(block.RequiresGridAllowance));
        Assert.All(BasicFormComponentsExtensions.Blocks, block => Assert.False(block.RequiresUser));
        Assert.Equal(9, BasicFormComponentsExtensions.Blocks.OfType<IAppFieldBlock>().Count());
        Assert.Equal(["text", "text", "text", "number", "date", "time", "datetime", "checkbox", "text"],
            BasicFormComponentsExtensions.Blocks.OfType<IAppFieldBlock>().Select(block => block.ValueKind));
        Assert.Equal([AppBlocksAliases.AppDisplay], BasicFormComponentsExtensions.Blocks.OfType<IAppFieldBlock>().Where(block => !block.Writes).Select(block => block.Alias));
        Assert.DoesNotContain(BasicFormComponentsExtensions.Blocks.OfType<IAppFieldBlock>(), block => block.OffersChoices);
        var definitions = new PackageDefinitions(typeof(BasicFormComponentsExtensions).Assembly);
        var aliases = definitions.Definitions("ContentTypes").Select(PackageDefinitions.Alias).ToHashSet();
        Assert.All(BasicFormComponentsExtensions.Blocks, block => Assert.Contains(block.Alias, aliases));
    }

    [Fact]
    public void The_autofill_choices_an_editor_sees_are_the_ones_the_view_knows()
    {
        var type = new PackageDefinitions(typeof(BasicFormComponentsExtensions).Assembly).Definitions("DataTypes").Single(definition => PackageDefinitions.Alias(definition) == "AppBlocks: Browser autofill");
        using var configuration = JsonDocument.Parse(type.Attribute("Configuration")!.Value);
        Assert.Equal(BrowserAutofill.Choices.Select(choice => choice.Choice), configuration.RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal("tel", BrowserAutofill.Token("Telephone"));
        Assert.Null(BrowserAutofill.Token(""));
        Assert.Null(BrowserAutofill.Token("Shoe size"));
    }

    [Fact]
    public async Task Each_field_renders_its_control_inside_the_forms_frame()
    {
        var resource = new BasicFields();
        await using var site = await BlockSite.BootAsync(configure: builder => builder.Services.AddSingleton<IFormResource>(resource));
        await site.PublishAsync();
        Guid pageKey;
        static string Id(System.Text.Json.Nodes.JsonNode block) => "field-" + Guid.Parse(block["contentKey"]!.GetValue<string>()).ToString("N");
        System.Text.Json.Nodes.JsonNode title, notes, amount, due, until, closed, at, stamp, done, shown, key, email, locked;
        using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentService>();
            var blocks = BlockPages.Empty();
            title = BlockPages.Add(blocks, AppBlocksAliases.AppText, ("field", "title"), ("required", "1"), ("placeholder", "A short title"), ("helpText", "Shown in lists."), ("copyButton", "1"));
            notes = BlockPages.Add(blocks, AppBlocksAliases.AppTextArea, ("field", "notes"));
            amount = BlockPages.Add(blocks, AppBlocksAliases.AppNumber, ("field", "amount"), ("defaultValue", "5"));
            due = BlockPages.Add(blocks, AppBlocksAliases.AppDate, ("field", "due"));
            until = BlockPages.Add(blocks, AppBlocksAliases.AppDate, ("field", "until"), ("hideTodayButton", "1"));
            closed = BlockPages.Add(blocks, AppBlocksAliases.AppDate, ("field", "closed"), ("readOnly", "1"));
            at = BlockPages.Add(blocks, AppBlocksAliases.AppTime, ("field", "at"));
            stamp = BlockPages.Add(blocks, AppBlocksAliases.AppDateTime, ("field", "stamp"));
            done = BlockPages.Add(blocks, AppBlocksAliases.AppCheckbox, ("field", "done"), ("required", "1"), ("readOnly", "1"));
            shown = BlockPages.Add(blocks, AppBlocksAliases.AppDisplay, ("field", "shown"));
            key = BlockPages.Add(blocks, AppBlocksAliases.AppText, ("field", "key"), ("hidden", "1"), ("defaultValue", "K-1"));
            // As the backoffice saves a dropdown's choice.
            email = BlockPages.Add(blocks, AppBlocksAliases.AppText, ("field", "email"), ("autofill", "[\"Email address\"]"));
            locked = BlockPages.Add(blocks, AppBlocksAliases.AppText, ("field", "phone"), ("readOnly", "1"), ("autofill", "[\"Telephone\"]"));
            BlockPages.Layout(blocks).Add(BlockPages.FormBlock(blocks, resource.Alias,
                [title, notes, amount, due, until, closed, at, stamp, done, shown, key, email, locked], []));
            BlockPages.SetValue(BlockPages.Blocks(blocks, "appForm").Single(), "skipUnsavedWarning", "1");
            Assert.Empty(ActivatorUtilities.CreateInstance<AppBlocksValidator>(scope.ServiceProvider).Validate(blocks.ToJsonString()));
            var page = contents.Create("Basic fields", contents.GetById(BlockSite.FormPageKey)!.ParentId, BlockSite.PageAlias);
            page.SetValue(BlockSite.BodyAlias, blocks.ToJsonString());
#pragma warning disable CS0618
            Assert.True(contents.Save(page).Success);
            var published = contents.Publish(page, ["*"]);
            Assert.True(published.Success, string.Join("; ", published.EventMessages?.GetAll().Select(m => m.Message) ?? []));
#pragma warning restore CS0618
            pageKey = page.Key;
        }
        await site.WaitForPublishedAsync(pageKey);
        using var client = site.CreateClient();
        var html = Squash(await client.GetStringAsync("/basic-fields/"));

        // The frame: label, required mark, help text and error line around the control, which the label points at.
        var document = new HtmlDocument();
        document.LoadHtml(html);
        var titleLabel = document.GetElementbyId(Id(title) + "-label");
        Assert.NotNull(titleLabel);
        Assert.Equal(Id(title), titleLabel.GetAttributeValue("for", ""));
        Assert.Equal("Title *", Squash(titleLabel.InnerText).Trim());
        var requiredMark = titleLabel.SelectSingleNode("span[@data-required-mark]");
        Assert.NotNull(requiredMark);
        Assert.Equal("true", requiredMark.GetAttributeValue("aria-hidden", ""));
        Assert.Null(requiredMark.Attributes["hidden"]);
        Assert.Contains($"<input id=\"{Id(title)}\" name=\"title\" data-field=\"title\" data-kind=\"text\" data-readonly=\"false\" type=\"text\"", html);
        Assert.Contains("placeholder=\"A short title\"", html);
        Assert.Equal("email", document.GetElementbyId(Id(email))!.GetAttributeValue("autocomplete", ""));
        Assert.Null(document.GetElementbyId(Id(title))!.Attributes["autocomplete"]);
        Assert.Null(document.GetElementbyId(Id(locked))!.Attributes["autocomplete"]);
        Assert.Contains($"<small id=\"{Id(title)}-help\">Shown in lists.</small> <span id=\"{Id(title)}-error\" class=\"app-field-error\"></span>", html);
        Assert.Contains($"<textarea id=\"{Id(notes)}\" name=\"notes\" data-field=\"notes\" data-kind=\"text\" data-readonly=\"false\" rows=\"4\"", html);
        Assert.Contains($"name=\"amount\" data-field=\"amount\" data-kind=\"number\" data-readonly=\"false\" type=\"number\" step=\"any\"", html);
        Assert.Contains("data-default=\"5\"", html);
        Assert.Contains("data-field=\"due\" data-kind=\"date\" data-readonly=\"false\" type=\"date\"", html);
        // An editable date field has a Today button; a field opts in to a Copy button, which the runtime shows where there is a clipboard.
        Assert.Contains("<button type=\"button\" class=\"app-field-today\" form=\"\" data-today-for=\"due\" aria-label=\"Today: Due\">Today</button>", html);
        Assert.Contains("<button type=\"button\" class=\"app-field-copy\" form=\"\" data-copy-field=\"title\" hidden aria-label=\"Copy Title\">Copy</button>", html);
        Assert.Single(document.DocumentNode.SelectNodes("//button[@data-copy-field]")!);
        // Each button shares a row with its control. Hide Today button and a read-only date field leave the Today button out.
        Assert.Equal(["title", "due"], document.DocumentNode.SelectNodes("//div[@class='app-field-control']")!
            .Select(row => row.SelectSingleNode("input")!.GetAttributeValue("data-field", "")));
        Assert.Equal("app-field-control", document.DocumentNode.SelectSingleNode("//button[@data-copy-field]")?.ParentNode?.GetAttributeValue("class", ""));
        Assert.Equal(["due"], document.DocumentNode.SelectNodes("//button[@data-today-for]")!.Select(button => button.GetAttributeValue("data-today-for", "")));
        Assert.Contains("data-field=\"until\" data-kind=\"date\" data-readonly=\"false\" type=\"date\"", html);
        Assert.Contains("data-field=\"closed\" data-kind=\"date\" data-readonly=\"true\" type=\"date\"", html);
        // The Form block's Don't warn about unsaved changes turns the prompt off.
        Assert.Equal("off", document.DocumentNode.SelectSingleNode("//form[@data-app-form]")!.GetAttributeValue("data-unsaved-warning", ""));
        Assert.Contains("data-field=\"at\" data-kind=\"time\" data-readonly=\"false\" type=\"time\"", html);
        Assert.Contains("data-field=\"stamp\" data-kind=\"datetime\" data-readonly=\"false\" type=\"datetime-local\"", html);
        // A read-only checkbox is disabled rather than read only, and a checkbox is never required by the browser.
        Assert.Contains($"<input id=\"{Id(done)}\" name=\"done\" data-field=\"done\" data-kind=\"checkbox\" data-readonly=\"true\" type=\"checkbox\" readonly=\"readonly\" disabled=\"disabled\"", html);
        // A Display value without a link template is a read-only text box.
        Assert.Contains($"<input id=\"{Id(shown)}\" name=\"shown\" data-field=\"shown\" data-kind=\"text\" data-readonly=\"true\" type=\"text\" readonly=\"readonly\"", html);
        // A hidden field has no frame and no grid cell.
        Assert.Contains($"<input type=\"hidden\" id=\"{Id(key)}\" name=\"key\" data-field=\"key\" data-kind=\"text\" data-readonly=\"false\" data-label=\"Key\" data-default=\"K-1\" />", html);
        Assert.DoesNotContain($"{Id(key)}-label", html);
        // None of these controls needs a script of its pack.
        Assert.DoesNotContain("AppBlocks.BasicFormComponents/", html);
    }

    private sealed class BasicFields : IFormResource
    {
        public string Alias => "basic.fields";
        public string ContractVersion => "1";
        public IReadOnlyList<FormField> Fields => [new("title", "Title", "text"), new("notes", "Notes", "text"), new("amount", "Amount", "number"),
            new("due", "Due", "date"), new("until", "Until", "date"), new("closed", "Closed", "date"), new("at", "At", "time"), new("stamp", "Stamp", "datetime"), new("done", "Done", "checkbox"), new("shown", "Shown", "text"),
            new("key", "Key", "text"), new("email", "Email", "text"), new("phone", "Phone", "text")];
        public Task<FormResult> InitializeAsync(FormExecutionContext context, CancellationToken ct) => Task.FromResult(FormResult.Ok(new(null, null, new Dictionary<string, object?>(), new(Create: true))));
        public Task<FormResult> LoadAsync(string key, FormExecutionContext context, CancellationToken ct) => Task.FromResult(FormResult.Ok(new(key, "1", new Dictionary<string, object?>(), new(Update: true))));
        public Task<FormResult> CreateAsync(JsonElement input, FormExecutionContext context, CancellationToken ct) => LoadAsync("1", context, ct);
        public Task<FormResult> UpdateAsync(string key, JsonElement input, string? checksum, FormExecutionContext context, CancellationToken ct) => LoadAsync(key, context, ct);
        public Task<FormResult> DeleteAsync(string key, string? checksum, FormExecutionContext context, CancellationToken ct) => Task.FromResult(FormResult.Denied());
    }
}
