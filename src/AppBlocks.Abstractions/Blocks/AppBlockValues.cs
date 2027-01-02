using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Umbraco.Cms.Core.PropertyEditors;
using static Umbraco.Cms.Core.PropertyEditors.BlockGridConfiguration;

namespace AurorisNet.AppBlocks.Blocks;

/// <summary>
/// One block placed on a grid, list or area, as <see cref="AppBlockValues"/> made it. <see cref="Place"/> puts other blocks in one of
/// its areas, by the area's alias in the Forms container's grid, such as a form's <c>fields</c> and <c>actions</c>.
/// </summary>
public sealed class AppBlockItem
{
    private readonly Dictionary<string, List<AppBlockItem>> areas = new(StringComparer.Ordinal);
    private readonly BlockGridAreaConfiguration[] areaDefinitions;
    private readonly Guid? settingsKey;

    internal AppBlockItem(Guid key, string alias, int columnSpan, BlockGridAreaConfiguration[] areaDefinitions, Guid? settingsKey)
    {
        Key = key;
        Alias = alias;
        ColumnSpan = columnSpan;
        this.areaDefinitions = areaDefinitions;
        this.settingsKey = settingsKey;
    }

    public Guid Key { get; }
    public string Alias { get; }
    public int ColumnSpan { get; }
    public Guid? SettingsKey => settingsKey;

    /// <summary>Places <paramref name="items"/> at the end of the area <paramref name="area"/>; an area the block's grid entry lacks is refused.</summary>
    public AppBlockItem Place(string area, params AppBlockItem[] items)
    {
        if (!areaDefinitions.Any(definition => definition.Alias == area))
            throw new ArgumentException($"The Forms container's grid gives {Alias} no area '{area}'.", nameof(area));
        if (!areas.TryGetValue(area, out var list)) areas[area] = list = [];
        list.AddRange(items);
        return this;
    }

    internal JsonObject Layout() => new() {
        ["contentKey"] = Key.ToString(), ["settingsKey"] = settingsKey?.ToString(), ["columnSpan"] = ColumnSpan, ["rowSpan"] = 1,
        // Every area the grid entry declares, empty or not, as the backoffice saves it.
        ["areas"] = new JsonArray(areaDefinitions.Select(area => (JsonNode)new JsonObject {
            ["key"] = area.Key.ToString(),
            ["items"] = new JsonArray(areas.GetValueOrDefault(area.Alias!)?.Select(item => (JsonNode)item.Layout()).ToArray() ?? []),
        }).ToArray()),
    };

    internal JsonObject ListLayout() => new() {
        ["contentKey"] = Key.ToString(),
        ["settingsKey"] = settingsKey?.ToString(),
    };
}

/// <summary>
/// A Block Grid or Block List value built from aliases or element type keys, for a plugin that installs pages from code: fields, a form with its Form Interface and
/// actions, and any other built-in or custom block, with every built-in element type and area key taken from the package's schema, so no caller writes a GUID for them.
/// A block's own key derives from the <c>id</c> it is given, so installing the same page again writes the same keys; without one
/// it is new each time. Give each page ids of its own, because Umbraco keeps the values of a block by its key, and two pages that
/// share one show each other's values, conditions included. <see cref="ToJson"/> gives the value to set on a Block Grid property, and <see cref="ToBlockListJson"/> gives the value for a Block List property.
/// </summary>
public sealed class AppBlockValues
{
    private readonly List<JsonObject> contentData = [];
    private readonly List<JsonObject> settingsData = [];
    private readonly List<AppBlockItem> layout = [];
    private readonly HashSet<Guid> keys = [];

    /// <summary>Deterministic block content key for <paramref name="name"/>, matching the key derivation used by <see cref="Add(string, object?, string?, int, object?)"/>.</summary>
    public static Guid BlockKey(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return BlockDefinitionKeys.Key("block:" + name);
    }

    /// <summary>Formats an Umbraco UDI string for <paramref name="key"/> (defaulting to <c>umb://document/{key:N}</c>).</summary>
    public static string Udi(Guid key, string entityType = "document")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityType);
        return $"umb://{entityType}/{key:N}";
    }

    /// <summary>Reads the key stored by a document picker as a GUID or document UDI.</summary>
    public static Guid? DocumentKey(string value)
    {
        if (Guid.TryParse(value, out var key)) return key;
        const string prefix = "umb://document/";
        return value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && Guid.TryParse(value[prefix.Length..], out key) ? key : null;
    }

    /// <summary>
    /// Adds a block of element type <paramref name="alias"/> with <paramref name="values"/>, an object or dictionary whose members are
    /// the element's property aliases, and returns its item for the caller to place: on the page with <see cref="Place"/> or in an area.
    /// </summary>
    /// <param name="id">A stable name for the block, unique in the site, which its key derives from.</param>
    /// <param name="columnSpan">The columns it spans of the grid or area it is placed in, which are twelve in the Forms container.</param>
    /// <param name="settings">Optional settings property values when the element type has a settings element type in the schema.</param>
    public AppBlockItem Add(string alias, object? values = null, string? id = null, int columnSpan = 12, object? settings = null)
    {
        var typeKey = BlockDefinitionKeys.Key(alias);
        var definition = BlockTypes.Value.GetValueOrDefault(typeKey);
        if (settings is not null && definition?.SettingsElementTypeKey is null)
            throw new ArgumentException($"Element type '{alias}' has no settings element type in the Forms container's grid.", nameof(settings));
        return Add(typeKey, values, key: null, id: id, columnSpan: columnSpan, settingsElementTypeKey: definition?.SettingsElementTypeKey, settings: settings, alias: alias);
    }

    /// <summary>
    /// Adds a block of any element type identified by <paramref name="elementTypeKey"/> (built-in, companion, or site-specific),
    /// with optional <paramref name="values"/>, explicit <paramref name="key"/> or deterministic <paramref name="id"/>, and optional settings.
    /// </summary>
    public AppBlockItem Add(Guid elementTypeKey, object? values = null, Guid? key = null, string? id = null, int columnSpan = 12,
        Guid? settingsElementTypeKey = null, object? settings = null, string? alias = null)
    {
        var itemKey = key ?? (id is null ? Guid.NewGuid() : BlockKey(id));
        if (!keys.Add(itemKey))
            throw new ArgumentException(id is not null ? $"Another block in this value already has the id '{id}'." : $"Another block in this value already has the key '{itemKey}'.", id is not null ? nameof(id) : nameof(key));
        var definition = BlockTypes.Value.GetValueOrDefault(elementTypeKey);
        var resolvedSettingsType = settingsElementTypeKey ?? definition?.SettingsElementTypeKey;
        if (settings is not null && resolvedSettingsType is null)
            throw new ArgumentException("Specify settingsElementTypeKey when providing settings for a block without a schema settings type.", nameof(settingsElementTypeKey));
        var content = Element(elementTypeKey, itemKey, values);
        Guid? settingsKey = null;
        if (resolvedSettingsType is Guid settingsType)
        {
            // Umbraco creates this element on opening a block if it is missing, even with all settings at their defaults.
            settingsKey = BlockDefinitionKeys.Key($"settings:{itemKey:D}");
            settingsData.Add(Element(settingsType, settingsKey.Value, settings));
        }
        contentData.Add(content);
        return new AppBlockItem(itemKey, alias ?? elementTypeKey.ToString(), columnSpan, definition?.Areas ?? [], settingsKey);
    }

    /// <summary>A field block, such as <c>appText</c> or <c>appSelect</c>, bound to the resource's <paramref name="field"/>, with any other of its properties in <paramref name="values"/>.</summary>
    public AppBlockItem Field(string alias, string field, object? values = null, string? id = null, int columnSpan = 12)
    {
        if (!BlockDefinitionKeys.FieldAliases.Contains(alias)) throw new ArgumentException($"{alias} is not a field block.", nameof(alias));
        var properties = Properties(values);
        properties["field"] = field;
        return Add(alias, properties, id, columnSpan);
    }

    /// <summary>A form bound to the published SQL data source identified by <paramref name="dataSource"/>.</summary>
    public AppBlockItem Form(Guid dataSource, IEnumerable<AppBlockItem> fields, Guid? returnPage = null, string? keyParameter = null, object? actions = null,
        object? values = null, object? formInterface = null, string? id = null, int columnSpan = 12, bool returnWithKey = false)
        => Form(Udi(dataSource), fields, returnPage, keyParameter, actions, values, formInterface, id, columnSpan, returnWithKey);

    /// <summary>
    /// A form on <paramref name="resource"/>, a C# class or a published data source: its Form Interface names the resource, the query
    /// parameter that carries a record's key and the page Save and Cancel return to; <paramref name="fields"/> go in its fields area and
    /// an Actions block with <paramref name="actions"/> (its labels, say) in its actions area. <paramref name="values"/> are the form
    /// block's own, such as its heading; <paramref name="formInterface"/> adds to the interface's, such as <c>viewOnly</c>.
    /// </summary>
    public AppBlockItem Form(string resource, IEnumerable<AppBlockItem> fields, Guid? returnPage = null, string? keyParameter = null, object? actions = null,
        object? values = null, object? formInterface = null, string? id = null, int columnSpan = 12, bool returnWithKey = false)
    {
        var settings = Properties(formInterface);
        settings["resource"] = resource;
        var properties = Properties(values);
        settings["keyParameter"] = keyParameter ?? (properties["parentForm"] is null ? "id" : "detailId");
        if (returnPage is { } page) settings["returnPage"] = Udi(page);
        if (returnWithKey) settings["returnWithKey"] = true;
        var interfaceKey = id is null ? Guid.NewGuid() : BlockDefinitionKeys.Key("block:" + id + ":interface");
        properties["formInterface"] = new JsonObject {
            ["contentData"] = new JsonArray(Element(BlockDefinitionKeys.Key("appFormInterface"), interfaceKey, settings)), ["settingsData"] = new JsonArray(),
            ["expose"] = new JsonArray(Expose(interfaceKey)),
            ["layout"] = new JsonObject { ["Umbraco.SingleBlock"] = new JsonArray(new JsonObject { ["contentKey"] = interfaceKey.ToString(), ["settingsKey"] = null }) },
        };
        var form = Add("appForm", properties, id, columnSpan);
        form.Place("fields", [.. fields]);
        form.Place("actions", Add("appActions", actions, id is null ? null : id + ":actions"));
        return form;
    }

    /// <summary>Places <paramref name="items"/> on the page's own grid or list, in order.</summary>
    public AppBlockValues Place(params AppBlockItem[] items)
    {
        layout.AddRange(items);
        return this;
    }

    /// <summary>The Block Grid value as the backoffice saves it.</summary>
    public string ToJson() => new JsonObject {
        ["contentData"] = new JsonArray(contentData.Select(block => (JsonNode)block.DeepClone()).ToArray()),
        ["settingsData"] = new JsonArray(settingsData.Select(block => (JsonNode)block.DeepClone()).ToArray()),
        ["expose"] = new JsonArray(contentData.Select(block => (JsonNode)Expose(Guid.Parse(block["key"]!.GetValue<string>()))).ToArray()),
        ["layout"] = new JsonObject { ["Umbraco.BlockGrid"] = new JsonArray(layout.Select(item => (JsonNode)item.Layout()).ToArray()) },
    }.ToJsonString();

    /// <summary>The Block List value as the backoffice saves it.</summary>
    public string ToBlockListJson() => new JsonObject {
        ["contentData"] = new JsonArray(contentData.Select(block => (JsonNode)block.DeepClone()).ToArray()),
        ["settingsData"] = new JsonArray(settingsData.Select(block => (JsonNode)block.DeepClone()).ToArray()),
        ["expose"] = new JsonArray(contentData.Select(block => (JsonNode)Expose(Guid.Parse(block["key"]!.GetValue<string>()))).ToArray()),
        ["layout"] = new JsonObject { ["Umbraco.BlockList"] = new JsonArray(layout.Select(item => (JsonNode)item.ListLayout()).ToArray()) },
    }.ToJsonString();

    /// <summary>Builds a Block List JSON value using a fresh <see cref="AppBlockValues"/> instance.</summary>
    public static string BlockList(Action<AppBlockValues> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        var values = new AppBlockValues();
        build(values);
        return values.ToBlockListJson();
    }

    private static JsonObject Element(Guid typeKey, Guid key, object? values) => new() {
        ["key"] = key.ToString(), ["contentTypeKey"] = typeKey.ToString(),
        ["values"] = new JsonArray(Properties(values).Select(pair => (JsonNode)new JsonObject {
            ["alias"] = pair.Key, ["culture"] = null, ["segment"] = null, ["editorAlias"] = null, ["value"] = pair.Value?.DeepClone(),
        }).ToArray()),
    };

    private static JsonObject Expose(Guid key) => new() { ["contentKey"] = key.ToString(), ["culture"] = null, ["segment"] = null };

    /// <summary>The members of an object or dictionary as property values; a value that is not text is written as the editor stores it, as JSON.</summary>
    private static JsonObject Properties(object? values) => values switch {
        null => [],
        JsonObject json => (JsonObject)json.DeepClone(),
        _ => JsonSerializer.SerializeToNode(values) as JsonObject ?? throw new ArgumentException("Give the values as an object or a dictionary.", nameof(values)),
    };

    private static readonly Lazy<Dictionary<Guid, BlockGridBlockConfiguration>> BlockTypes = new(ReadBlockTypes);

    // Read from the package's own grid definition, so the keys are the ones the schema installs.
    private static Dictionary<Guid, BlockGridBlockConfiguration> ReadBlockTypes()
    {
        using var stream = typeof(AppBlockValues).Assembly.GetManifestResourceStream("AppBlocks.FormsContainerGrid.xml")
            ?? throw new InvalidOperationException("The embedded Forms container grid definition is missing.");
        var configuration = JsonSerializer.Deserialize<BlockGridConfiguration>(XElement.Load(stream).Attribute("Configuration")!.Value, JsonSerializerOptions.Web)!;
        return configuration.Blocks.ToDictionary(block => block.ContentElementTypeKey);
    }
}
