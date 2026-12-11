using System.Text.RegularExpressions;
using AurorisNet.AppBlocks.BasicListFormComponents;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Setup;
using Umbraco.Cms.Core.Models.PublishedContent;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>
/// The list field blocks as the pack registers them, and a Select inside the form's frame. SearchSelectTests and ShuttleTests cover
/// the Searchable select and the Shuttle with their scripts.
/// </summary>
[Collection("Standalone Umbraco")]
public sealed partial class ListFieldRenderingTests
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [Fact]
    public void The_pack_registers_each_block_with_its_view_and_ships_its_definitions()
    {
        Assert.Equal([AppBlocksAliases.AppSelect, AppBlocksAliases.AppSearchSelect, AppBlocksAliases.AppShuttle],
            BasicListFormComponentsExtensions.Blocks.Select(block => block.Alias));
        Assert.All(BasicListFormComponentsExtensions.Blocks, block => Assert.False(block.RequiresGridAllowance));
        var fields = BasicListFormComponentsExtensions.Blocks.Cast<IAppFieldBlock>().ToArray();
        Assert.All(fields, block => Assert.True(block.OffersChoices && block.Writes));
        var multiple = new TestSettings((AppBlockField.MultipleAlias, "1"));
        Assert.Equal([false, true, true], fields.Select(block => block.StoresMultipleValues(multiple)));
        Assert.Equal(["text", "csv", "shuttle"], fields.Select(block => block.Kind(new("x", "X", "text"), multiple)));
        var definitions = new PackageDefinitions(typeof(BasicListFormComponentsExtensions).Assembly);
        var aliases = definitions.Definitions("ContentTypes").Select(PackageDefinitions.Alias).ToHashSet();
        Assert.All(BasicListFormComponentsExtensions.Blocks, block => Assert.Contains(block.Alias, aliases));
        Assert.Contains("Application: List of values", definitions.Definitions("DataTypes").Select(PackageDefinitions.Alias));
    }

    [Theory]
    [InlineData(AppBlocksAliases.AppSelect, "field-1")]
    [InlineData(AppBlocksAliases.AppSearchSelect, "field-1-picker")]
    [InlineData(AppBlocksAliases.AppShuttle, "field-1-available")]
    public void The_form_can_get_the_label_target_before_rendering_the_control(string alias, string target)
    {
        var field = BasicListFormComponentsExtensions.Blocks.OfType<IAppFieldBlock>().Single(block => block.Alias == alias);
        var element = TestStubs.Stub<IPublishedElement>((method, _) => throw new NotSupportedException(method.Name));
        Assert.Equal(target, field.PrepareControl("field-1", element, null, default).LabelFor);
    }

    [Fact]
    public async Task A_select_renders_its_choices_inside_the_forms_frame()
    {
        await using var site = await BlockSite.StartAsync();
        using var member = await site.SignInMemberAsync(site.CreateMember("select.member", "select.member@example.invalid", "Select member"));
        var html = Whitespace().Replace(await (await site.GetPageAsync(member, "/orders-form/")).Content.ReadAsStringAsync(), " ");
        var region = BlockPages.Blocks(site.FormContent, AppBlocksAliases.AppSelect).Single(block => BlockPages.Value(block, "field")!.ToString() == "region");
        var id = "field-" + Guid.Parse(region["key"]!.GetValue<string>()).ToString("N");
        Assert.Contains($"<label id=\"{id}-label\" for=\"{id}\">", html);
        Assert.Contains($"<select id=\"{id}\" name=\"region\" data-field=\"region\" data-kind=\"text\"", html);
        Assert.Contains($"<small id=\"{id}-help\">", html);
        Assert.Contains($"<span id=\"{id}-error\" class=\"app-field-error\"></span>", html);
    }
}
