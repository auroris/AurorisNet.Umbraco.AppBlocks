using System.Text.Json.Nodes;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.DeliveryApi;
using Umbraco.Cms.Core.Logging;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.PropertyEditors;
using Umbraco.Cms.Core.PropertyEditors.ValueConverters;
using Umbraco.Cms.Core.PublishedCache;
using Umbraco.Cms.Core.Serialization;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.Blocks;

/// <summary>
/// Makes up for two gaps in how Umbraco 19.0.0 reads a Block Grid. Delete it when <c>BlockPropertyValueCreatorBase</c> has neither.
/// It reads the content of the first two levels only, so a field in a region in a form is missing from the page. It also reads the items
/// of an area that the grid does not define, and renders nothing for it, so this converter lists the deeper blocks in such an area.
/// And it throws for a block whose element type the site does not have, such as one of a plugin that was removed, so this converter
/// leaves out the blocks that the grid does not allow, which never render.
/// </summary>
[DefaultPropertyValueConverter(typeof(BlockGridPropertyValueConverter), typeof(JsonValueConverter))]
internal sealed class NestedAreasBlockGridConverter(IProfilingLogger profiling, BlockEditorConverter blocks, IJsonSerializer serializer,
    IApiElementBuilder elements, BlockGridPropertyValueConstructorCache constructors, IVariationContextAccessor variation,
    BlockEditorVarianceHandler variance, ILanguageService languages, IPropertyRenderingContextAccessor rendering, IElementCacheService elementCache)
    : BlockGridPropertyValueConverter(profiling, blocks, serializer, elements, constructors, variation, variance, languages, rendering, elementCache)
{
    public override object? ConvertSourceToIntermediate(IPublishedElement owner, IPublishedPropertyType propertyType, object? source, bool preview)
        => source is string { Length: > 0 } json && propertyType.DataType.ConfigurationAs<BlockGridConfiguration>() is { } grid
            ? Readable(json, grid.Blocks.Select(block => block.ContentElementTypeKey).ToHashSet()) : source;

    private static string Readable(string json, HashSet<Guid> allowed)
    {
        var value = JsonNode.Parse(json);
        value?["contentData"]?.AsArray().RemoveAll(block => !Guid.TryParse((string?)block?["contentTypeKey"], out var type) || !allowed.Contains(type));
        foreach (var block in value?["layout"]?[Constants.PropertyEditors.Aliases.BlockGrid]?.AsArray() ?? [])
        {
            var deeper = Items(block).SelectMany(Items).SelectMany(WithItems).Select(item => item!.DeepClone()).ToArray();
            if (deeper.Length > 0) block!["areas"]!.AsArray().Add(new JsonObject { ["key"] = Guid.Empty.ToString(), ["items"] = new JsonArray(deeper) });
        }
        return value?.ToJsonString() ?? json;
    }

    private static IEnumerable<JsonNode?> Items(JsonNode? block) => block?["areas"]?.AsArray().SelectMany(area => area?["items"]?.AsArray() ?? []) ?? [];
    private static IEnumerable<JsonNode?> WithItems(JsonNode? block) => Items(block).SelectMany(WithItems).Prepend(block);
}
