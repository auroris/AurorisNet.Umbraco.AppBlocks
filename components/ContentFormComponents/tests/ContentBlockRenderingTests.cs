using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.ContentFormComponents;
using AurorisNet.AppBlocks.Setup;
using Microsoft.Extensions.DependencyInjection;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>
/// The Rich text, HTML, CSS and JavaScript blocks on a page of their own and inside a form, rendered as they were when Block.cshtml
/// rendered them: rich text in a grid cell, raw HTML straight into the grid, and CSS and JavaScript collected for the page's head and body.
/// </summary>
public sealed partial class ContentBlockRenderingTests
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    private static string Squash(string html) => Whitespace().Replace(html, " ");

    private static JsonNode RichText(JsonNode page, string text) => BlockPages.Add(page, BlockDefinitionKeys.RichTextAlias,
        ("text", "{\"blocks\":{\"contentData\":[],\"settingsData\":[],\"expose\":[],\"layout\":{}},\"markup\":\"<p>" + text + "</p>\"}"));

    [Fact]
    public void The_pack_registers_each_block_with_its_own_view_and_ships_its_definitions()
    {
        Assert.Equal([BlockDefinitionKeys.RichTextAlias, BlockDefinitionKeys.HtmlAlias, BlockDefinitionKeys.CssAlias, BlockDefinitionKeys.ScriptAlias], ContentBlock.All.Select(block => block.Alias));
        Assert.All(ContentBlock.All, block => Assert.False(((IAppBlockPlugin)block).RequiresGridAllowance));
        Assert.All(ContentBlock.All, block => Assert.False(block.RequiresUser));
        Assert.Equal([true, false, false, false], ContentBlock.All.Select(block => block.OccupiesCell(null!)));
        var definitions = new PackageDefinitions(typeof(ContentFormComponentsExtensions).Assembly);
        var aliases = definitions.Definitions("ContentTypes").Select(PackageDefinitions.Alias).ToHashSet();
        Assert.All(ContentBlock.All, block => Assert.Contains(block.Alias, aliases));
        var dataTypes = definitions.Definitions("DataTypes").Select(PackageDefinitions.Alias).ToHashSet();
        Assert.All(new[] { "Application: CSS", "Application: HTML", "Application: JavaScript", "Application: Rich text" }, name => Assert.Contains(name, dataTypes));
    }

    [Fact]
    [Trait("Category", "Site")]
    public async Task Each_block_renders_as_the_baseline_on_a_page_and_inside_a_form()
    {
        var page = BlockPages.ContentBlocksForm();
        var layout = BlockPages.Layout(page);
        layout.Insert(0, BlockPages.Add(page, BlockDefinitionKeys.HtmlAlias, ("html", "<p>top html</p>")));
        layout.Insert(1, RichText(page, "top rich text"));
        layout.Insert(2, BlockPages.Add(page, BlockDefinitionKeys.CssAlias, ("css", ".top { color: red; }")));
        layout.Insert(3, BlockPages.Add(page, BlockDefinitionKeys.ScriptAlias, ("script", "window.top1 = 1;")));
        var captured = new ConcurrentQueue<AppPageAssets>();
        await using var site = await BlockSite.BootAsync(configure: builder => {
            // A plain site's grid does not offer the blocks that run editor-written code; a host allows them.
            var blocks = (AppBlocksBuilder)builder.Services.First(d => d.ServiceType == typeof(AppBlocksBuilder)).ImplementationInstance!;
            foreach (var alias in new[] { BlockDefinitionKeys.HtmlAlias, BlockDefinitionKeys.CssAlias, BlockDefinitionKeys.ScriptAlias })
                blocks.AllowInBlockGrid(BlockDefinitionKeys.FormsContainerGridKey, alias, "Content");
            builder.Services.AddScoped(_ => { var assets = new AppPageAssets(); captured.Enqueue(assets); return assets; });
        });
        foreach (var name in new[] { "contentData", "settingsData", "expose", "layout" }) site.FormContent[name] = page[name]!.DeepClone();
        await site.PublishAsync();
        await site.WaitForPublishedAsync(BlockSite.FormPageKey);
        using var member = await site.SignInMemberAsync(site.CreateMember("content.member", "content.member@example.invalid", "Content member"));
        var html = Squash(await (await site.GetPageAsync(member, "/orders-form/")).Content.ReadAsStringAsync());

        // Raw HTML goes straight into the grid, with no cell around it.
        Assert.Contains("<div class=\"ah-grid umb-block-grid__layout-container\" data-grid-columns=\"12\"> <p>top html</p> <div class=\"ah-grid__item", html);
        Assert.Contains("<div class=\"callout\"><p>Raw HTML.</p></div>", html);
        // Rich text takes a cell and the theme's typography hook.
        Assert.Contains("<div class=\"ah-grid__item umb-block-grid__layout-item\" data-content-element-type-alias=\"appRichText\" data-col-span=\"12\" data-row-span=\"1\"> <div class=\"ah-rich-text\"><p>top rich text</p></div> </div>", html);
        Assert.Contains("<div class=\"ah-rich-text\"><p>Content blocks sit in a form beside its fields.</p></div>", html);
        // CSS and JavaScript render nothing where they sit, and neither has a cell.
        Assert.DoesNotContain("color: red", html);
        Assert.DoesNotContain("data-content-element-type-alias=\"appCss\"", html);
        Assert.DoesNotContain("data-content-element-type-alias=\"appScript\"", html);
        Assert.DoesNotContain("data-content-element-type-alias=\"appHtml\"", html);
        // They are collected once each, in page order, for the head and the end of the body.
        var assets = captured.Single(item => item.Styles.Count > 0);
        Assert.Equal([".top { color: red; }", ".callout { padding: 1rem; }"], assets.Styles);
        Assert.Equal(["window.top1 = 1;", "document.title = 'Content blocks';"], assets.Scripts);
    }
}
