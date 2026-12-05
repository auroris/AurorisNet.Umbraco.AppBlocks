using AurorisNet.AppBlocks.Setup;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Entities;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Strings;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>
/// What the uninstall check counts as AppBlocks content still in use: rich text saved as plain markup holds no blocks, while a
/// block value that cannot be read, in a block editor or in rich text stored as JSON, cannot be proved safe to discard.
/// </summary>
public sealed class SchemaUsageTests
{
    private static readonly Guid Definition = Guid.NewGuid();
    private static readonly IShortStringHelper Strings = TestStubs.Stub<IShortStringHelper>((method, args) =>
        method.ReturnType == typeof(string) ? args?.OfType<string>().FirstOrDefault() : null);

    [Theory]
    [InlineData("<p>Plain <strong>HTML</strong> with { braces }</p>")]
    [InlineData("   <div>Indented markup</div>")]
    [InlineData("Just text")]
    public void Rich_text_holding_plain_markup_is_not_in_use(string markup)
        => Assert.Empty(Find(Document("Umbraco.RichText", markup)));

    [Fact]
    public void Rich_text_whose_blocks_name_no_AppBlocks_definition_is_not_in_use()
        => Assert.Empty(Find(Document("Umbraco.RichText", """{"markup":"<p>Hi</p>","blocks":{"contentData":[{"contentTypeKey":"%KEY%"}]}}"""
            .Replace("%KEY%", Guid.NewGuid().ToString(), StringComparison.Ordinal))));

    [Fact]
    public void Rich_text_whose_blocks_name_an_AppBlocks_definition_is_in_use()
        => Assert.Contains("'Page' (", Assert.Single(Find(Document("Umbraco.RichText", """{"markup":"<p>Hi</p>","blocks":{"contentData":[{"contentTypeKey":"%KEY%"}]}}"""
            .Replace("%KEY%", Definition.ToString(), StringComparison.Ordinal)))));

    [Fact]
    public void Rich_text_stored_as_unreadable_JSON_is_in_use()
        => Assert.Single(Find(Document("Umbraco.RichText", """{"markup": "<p>cut off""")));

    [Theory]
    [InlineData("Umbraco.BlockList", "<p>Not JSON at all</p>")]
    [InlineData("Umbraco.BlockGrid", "{\"layout\": ")]
    public void An_unreadable_block_editor_value_is_in_use(string editor, string value)
        => Assert.Contains("unreadable blocks", Assert.Single(Find(Document(editor, value))), StringComparison.Ordinal);

    [Fact]
    public void A_block_editor_value_without_AppBlocks_definitions_is_not_in_use()
        => Assert.Empty(Find(Document("Umbraco.BlockList", """{"layout":{},"contentData":[{"contentTypeKey":"%KEY%"}]}"""
            .Replace("%KEY%", Guid.NewGuid().ToString(), StringComparison.Ordinal))));

    private static Content Document(string editor, string value)
    {
        var type = new ContentType(Strings, -1) { Alias = "page", Name = "Page", Key = Guid.NewGuid() };
        type.AddPropertyType(new PropertyType(Strings, editor, ValueStorageType.Ntext, "body") { Name = "Body" });
        var content = new Content("Page", -1, type) { Key = Guid.NewGuid() };
        content.SetValue("body", value);
        return content;
    }

    private static List<string> Find(Content document)
    {
        var entity = TestStubs.Stub<IEntitySlim>((method, _) => method.Name == "get_Key" ? document.Key : null);
        var entities = TestStubs.Stub<IEntityService>((method, args) => {
            Assert.Equal(nameof(IEntityService.GetPagedDescendants), method.Name);
            var documents = (UmbracoObjectTypes)args![0]! == UmbracoObjectTypes.Document;
            args[3] = documents ? 1L : 0L;
            return documents ? new[] { entity } : Array.Empty<IEntitySlim>();
        });
        var contents = TestStubs.Stub<IContentService>((method, args) =>
            method.Name == nameof(IContentService.GetById) && args?[0] is Guid key && key == document.Key ? document : null);
        var usage = new SchemaUsage(entities, contents, TestStubs.Stub<IMediaService>((_, _) => null), TestStubs.Stub<IMemberService>((_, _) => null),
            TestStubs.Stub<IElementService>((_, _) => null), TestStubs.Stub<IContentTypeService>((_, _) => null));
        return usage.Find(new HashSet<Guid> { Definition }, CancellationToken.None).ToList();
    }
}
