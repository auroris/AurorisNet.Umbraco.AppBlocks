using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.LayoutFormComponents;
using AurorisNet.AppBlocks.Setup;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>
/// The column layouts, regions and fieldset on a page of their own and inside a form, compared with the markup Block.cshtml rendered
/// for the same page before the blocks moved to this pack: Baseline/page-blocks.html is the page up to its form, whitespace collapsed.
/// </summary>
public sealed partial class LayoutBlockRenderingTests
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    private static string Squash(string html) => Whitespace().Replace(html, " ");

    private static JsonNode Html(JsonNode page, string text) => BlockPages.Add(page, BlockDefinitionKeys.HtmlAlias, ("html", "<p>" + text + "</p>"));
    private static JsonNode RichText(JsonNode page, string text) => BlockPages.Add(page, BlockDefinitionKeys.RichTextAlias,
        ("text", "{\"blocks\":{\"contentData\":[],\"settingsData\":[],\"expose\":[],\"layout\":{}},\"markup\":\"<p>" + text + "</p>\"}"));

    private static JsonNode Settings(JsonNode page, JsonNode layout, string alias, params (string Alias, string Value)[] values)
    {
        var key = Guid.NewGuid().ToString();
        var block = new JsonObject { ["key"] = key, ["contentTypeKey"] = BlockDefinitionKeys.Key(alias).ToString(), ["values"] = new JsonArray() };
        foreach (var value in values) BlockPages.SetValue(block, value.Alias, value.Value);
        page["settingsData"]!.AsArray().Add(block);
        layout["settingsKey"] = key;
        return layout;
    }

    private static JsonNode Titled(JsonNode page, JsonNode layout, string heading, string? help = null)
    {
        var block = page["contentData"]!.AsArray().Single(item => item!["key"]!.GetValue<string>() == layout["contentKey"]!.GetValue<string>())!;
        BlockPages.SetValue(block, "heading", heading);
        if (help is not null) BlockPages.SetValue(block, "helpText", help);
        return layout;
    }

    /// <summary>Every layout block in each state its view distinguishes, on the page and in a form, with fixed keys so the ids are the baseline's.</summary>
    private static JsonNode Page()
    {
        var page = BlockPages.Empty();
        var layout = BlockPages.Layout(page);
        layout.Add(Html(page, "top html"));
        layout.Add(RichText(page, "top rich text"));
        layout.Add(BlockPages.Add(page, BlockDefinitionKeys.CssAlias, ("css", ".top { color: red; }")));
        layout.Add(BlockPages.Add(page, BlockDefinitionKeys.ScriptAlias, ("script", "window.top1 = 1;")));
        layout.Add(BlockPages.Wrap(page, "appFullWidth", [Html(page, "full width")]));
        layout.Add(BlockPages.Wrap(page, "appColumns", [Html(page, "two left")], [Html(page, "two right")]));
        layout.Add(Settings(page, BlockPages.Wrap(page, "appColumns", [Html(page, "split left")], [Html(page, "split right")]), "appColumnsSettings", ("split", "4/8")));
        layout.Add(Settings(page, BlockPages.Wrap(page, "appColumns", [Html(page, "8 left")], [Html(page, "4 right")]), "appColumnsSettings", ("split", "8/4")));
        layout.Add(Settings(page, BlockPages.Wrap(page, "appColumns", [Html(page, "bad left")], [Html(page, "bad right")]), "appColumnsSettings", ("split", "5/5")));
        layout.Add(BlockPages.Wrap(page, "appThreeColumns", [Html(page, "three a")], [Html(page, "three b")], [Html(page, "three c")]));
        layout.Add(BlockPages.Wrap(page, BlockDefinitionKeys.RegionAlias, [RichText(page, "untitled region")]));
        layout.Add(Titled(page, BlockPages.Wrap(page, BlockDefinitionKeys.RegionAlias, [Html(page, "titled region")]), "Titled region"));
        var inner = Titled(page, BlockPages.Wrap(page, BlockDefinitionKeys.RegionAlias, [Html(page, "inner region")]), "Inner region");
        layout.Add(Settings(page, Titled(page, BlockPages.Wrap(page, BlockDefinitionKeys.RegionAlias, [inner, BlockPages.Add(page, BlockDefinitionKeys.CssAlias, ("css", ".nested { color: blue; }"))]), "Collapsible region"),
            "appRegionSettings", ("collapsible", "1")));
        layout.Add(Settings(page, BlockPages.Wrap(page, BlockDefinitionKeys.RegionAlias, [Html(page, "untitled collapsible")]), "appRegionSettings", ("collapsible", "1")));

        JsonNode[] content = [
            RichText(page, "form rich text"),
            BlockPages.Wrap(page, "appFormFullWidth", [BlockPages.Add(page, "appText", ("field", "customer"))]),
            Settings(page, BlockPages.Wrap(page, "appFormColumns", [BlockPages.Add(page, "appSelect", ("field", "region"))], [BlockPages.Add(page, "appNumber", ("field", "amount"))]), "appColumnsSettings", ("split", "8/4")),
            BlockPages.Wrap(page, "appFormThreeColumns", [BlockPages.Add(page, "appDate", ("field", "orderDate"))], [BlockPages.Add(page, "appTextArea", ("field", "notes"))], [Html(page, "form three html")]),
            Settings(page, Titled(page, BlockPages.Wrap(page, BlockDefinitionKeys.FormRegionAlias, [
                Titled(page, BlockPages.Wrap(page, "appFieldset", [BlockPages.Add(page, "appSelect", ("field", "status"))]), "Fieldset heading", "Fieldset help")]), "Form region"),
                "appRegionSettings", ("collapsible", "1")),
            BlockPages.Wrap(page, BlockDefinitionKeys.FormRegionAlias, [BlockPages.Wrap(page, "appFieldset", [RichText(page, "bare fieldset")])]),
            BlockPages.Add(page, BlockDefinitionKeys.CssAlias, ("css", ".form { color: green; }")),
            BlockPages.Add(page, BlockDefinitionKeys.ScriptAlias, ("script", "window.form1 = 1;")),
        ];
        layout.Add(BlockPages.FormBlock(page, SampleOrdersResource.ResourceAlias, content, [BlockPages.Add(page, "appActions", ("saveLabel", "Save order"))]));

        var keys = page["contentData"]!.AsArray().Concat(page["settingsData"]!.AsArray()).Select(item => item!["key"]!.GetValue<string>()).ToList();
        foreach (var form in BlockPages.Blocks(page, "appForm")) keys.AddRange(BlockPages.Value(form, "formInterface")!["contentData"]!.AsArray().Select(item => item!["key"]!.GetValue<string>()));
        var text = page.ToJsonString();
        for (var i = 0; i < keys.Count; i++) text = text.Replace(keys[i], $"00000000-0000-4000-8000-{i + 1:D12}", StringComparison.Ordinal);
        return JsonNode.Parse(text)!;
    }

    [Fact]
    public void The_pack_registers_each_block_with_its_view_and_ships_its_definitions()
    {
        Assert.Equal([.. BlockDefinitionKeys.ColumnLayoutAliases, BlockDefinitionKeys.RegionAlias, BlockDefinitionKeys.FormRegionAlias, "appFieldset"], LayoutBlock.All.Select(block => block.Alias));
        Assert.All(LayoutBlock.All, block => Assert.False(((IAppBlockPlugin)block).RequiresGridAllowance));
        Assert.All(LayoutBlock.All, block => Assert.True(((IAppBlockPlugin)block).OccupiesCell(null!)));
        Assert.Equal(["Fieldset.cshtml", "Layout.cshtml", "Region.cshtml"], LayoutBlock.All.Select(block => Path.GetFileName(block.ViewPath)).Distinct().Order(StringComparer.Ordinal));
        var definitions = new PackageDefinitions(typeof(LayoutFormComponentsExtensions).Assembly);
        var aliases = definitions.Definitions("ContentTypes").Select(PackageDefinitions.Alias).ToHashSet();
        Assert.All(LayoutBlock.All, block => Assert.Contains(block.Alias, aliases));
        Assert.Contains("Application: Column split", definitions.Definitions("DataTypes").Select(PackageDefinitions.Alias));
    }

    [Fact]
    [Trait("Category", "Site")]
    public async Task Each_block_renders_as_the_baseline_on_a_page_and_inside_a_form()
    {
        var page = Page();
        await using var site = await BlockSite.BootAsync(configure: builder => {
            // A plain site's grid does not offer raw HTML; a host allows it, and the baseline page holds it in every area.
            var blocks = (AppBlocksBuilder)builder.Services.First(d => d.ServiceType == typeof(AppBlocksBuilder)).ImplementationInstance!;
            foreach (var alias in new[] { BlockDefinitionKeys.HtmlAlias, BlockDefinitionKeys.CssAlias, BlockDefinitionKeys.ScriptAlias })
                blocks.AllowInBlockGrid(BlockDefinitionKeys.FormsContainerGridKey, alias, "Content");
        });
        foreach (var name in new[] { "contentData", "settingsData", "expose", "layout" }) site.FormContent[name] = page[name]!.DeepClone();
        // The views also draw what an earlier Umbraco release published: a split the list does not offer and a fieldset without a
        // heading. Publishing refuses both, so this site's definitions allow them.
        using (var scope = site.CreateScope())
        {
            var dataTypes = scope.ServiceProvider.GetRequiredService<IDataTypeService>();
            var split = (await dataTypes.GetAsync("Application: Column split"))!;
            split.ConfigurationData["items"] = new[] { "4/8", "6/6", "8/4", "5/5" };
            Assert.True((await dataTypes.UpdateAsync(split, Constants.Security.SuperUserKey)).Success);
            var types = scope.ServiceProvider.GetRequiredService<IContentTypeService>();
            var fieldset = types.Get("appFieldset")!;
            fieldset.PropertyTypes.Single(property => property.Alias == "heading").Mandatory = false;
            Assert.True((await types.UpdateAsync(fieldset, Constants.Security.SuperUserKey)).Success);
        }
        await site.PublishAsync();
        await site.WaitForPublishedAsync(BlockSite.FormPageKey);
        using var member = await site.SignInMemberAsync(site.CreateMember("layout.member", "layout.member@example.invalid", "Layout member"));
        var html = Squash(await (await site.GetPageAsync(member, "/orders-form/")).Content.ReadAsStringAsync());

        var form = html.IndexOf("<div class=\"ah-grid__item umb-block-grid__layout-item\" data-content-element-type-alias=\"appForm\"", StringComparison.Ordinal);
        Assert.True(form > 0);
        Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Baseline", "page-blocks.html")).TrimEnd(), html[..form].TrimEnd());

        // Inside the form: the form layouts keep the data type's grid inside each area, the form region folds, and the fieldsets carry their legend and help.
        string[] expected = [
            "<div class=\"ah-layout ah-layout--full-width umb-block-grid__area-container\" data-layout=\"appFormFullWidth\" data-area-grid-columns=\"12\"> <div class=\"ah-area ah-area--content umb-block-grid__area\" data-area-alias=\"content\" data-area-col-span=\"12\" data-area-row-span=\"1\"> <div class=\"ah-grid umb-block-grid__layout-container\" data-grid-columns=\"12\"",
            "<div class=\"ah-layout ah-layout--two-columns ah-layout--split-8-4 umb-block-grid__area-container\" data-layout=\"appFormColumns\" data-area-grid-columns=\"12\"> <div class=\"ah-area ah-area--left umb-block-grid__area\" data-area-alias=\"left\" data-area-col-span=\"8\" data-area-row-span=\"1\"> <div class=\"ah-grid umb-block-grid__layout-container\" data-grid-columns=\"6\"",
            "<div class=\"ah-layout ah-layout--three-columns umb-block-grid__area-container\" data-layout=\"appFormThreeColumns\" data-area-grid-columns=\"12\"> <div class=\"ah-area ah-area--left umb-block-grid__area\" data-area-alias=\"left\" data-area-col-span=\"4\" data-area-row-span=\"1\"> <div class=\"ah-grid umb-block-grid__layout-container\" data-grid-columns=\"4\"",
            "<details class=\"ah-region ah-region--collapsible\" id=\"region-00000000000040008000000000000045\" open> <summary class=\"ah-region__header\"><h3 class=\"ah-region__title\" id=\"region-00000000000040008000000000000045-title\">Form region</h3></summary> <div class=\"ah-region__body\">",
            "<fieldset class=\"app-fieldset\"> <legend>Fieldset heading</legend> <p class=\"app-fieldset-help\">Fieldset help</p> <div class=\"ah-grid umb-block-grid__layout-container\" data-grid-columns=\"12\"",
            "<div class=\"ah-region ah-region--untitled\" id=\"region-00000000000040008000000000000048\"> <div class=\"ah-region__body\">",
            "<fieldset class=\"app-fieldset\"> <div class=\"ah-grid umb-block-grid__layout-container\" data-grid-columns=\"12\"> <div class=\"ah-grid__item umb-block-grid__layout-item\" data-content-element-type-alias=\"appRichText\"",
        ];
        Assert.All(expected, fragment => Assert.Contains(fragment, html));
    }
}
