using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Extensions;

namespace AurorisNet.AppBlocks.Attachments;

/// <summary>The size and type limits that apply to one block: the page's choice within the site's configured maxima.</summary>
public sealed record AttachmentLimits(long MaxFileSize, IReadOnlyList<string> Extensions)
{
    private static readonly AttachmentSettings DefaultSettings = new();
    private AttachmentSettings? SiteSettings { get; init; } = Extensions.Count == 0 ? DefaultSettings : null;
    private bool UnrestrictedExtensions { get; init; } = Extensions.Count == 0;
    internal bool AllowsUploads => UnrestrictedExtensions || Extensions.Count > 0;

    /// <summary>What the file input's <c>accept</c> attribute says, or null when there are no extensions to suggest.</summary>
    public string? Accept => Extensions.Count == 0 ? null : string.Join(",", Extensions);

    public bool Accepts(string fileName)
        => (SiteSettings?.AllowsExtension(Path.GetExtension(fileName)) ?? true)
            && (Extensions.Count == 0 ? UnrestrictedExtensions : Extensions.Contains(Path.GetExtension(fileName).ToLowerInvariant(), StringComparer.Ordinal));

    /// <summary>
    /// A block's size in megabytes and its extensions, each capped by the configuration: a block cannot accept a
    /// larger file than the site allows, and when the site lists extensions a block can only list fewer.
    /// </summary>
    public static AttachmentLimits For(long? blockMegabytes, string? blockExtensions, AttachmentSettings settings)
    {
        var size = blockMegabytes is > 0 and var megabytes ? Math.Min(megabytes * 1024 * 1024, settings.MaxFileSize) : settings.MaxFileSize;
        var configured = Normalize(settings.AllowedExtensions);
        var chosen = Normalize(Parse(blockExtensions));
        var extensions = chosen.Count == 0 ? configured : chosen.Where(settings.AllowsExtension).ToArray();
        return new(size, extensions) { SiteSettings = settings, UnrestrictedExtensions = configured.Count == 0 && chosen.Count == 0 };
    }

    /// <summary>Extensions as an editor writes them: separated by commas, spaces or lines, with or without their dot.</summary>
    public static IReadOnlyList<string> Parse(string? text)
        => text?.Split([',', ';', ' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

    private static IReadOnlyList<string> Normalize(IEnumerable<string> extensions)
        => extensions.Select(e => (e.StartsWith('.') ? e : "." + e).ToLowerInvariant()).Distinct(StringComparer.Ordinal).ToArray();
}

/// <summary>
/// An Attachments block as authored: whose files it shows and what it lets people do. Without an owner resource the
/// files belong to the record of the form the block is placed in; with one, to the record of that resource whose
/// key the owner key names.
/// </summary>
public sealed record AttachmentBlock(string? Heading, string? Help, string? OwnerResource, string? OwnerKey, IReadOnlyList<string> Purposes,
    AttachmentLimits Limits, bool ReadOnly)
{
    public const string HeadingAlias = "heading", HelpAlias = "helpText", OwnerResourceAlias = "ownerResource", OwnerKeyAlias = "ownerKey",
        PurposesAlias = "purposes", MaxSizeAlias = "maxSize", AllowedTypesAlias = "allowedTypes", ReadOnlyAlias = "readOnly";

    /// <summary>Whether the files belong to the enclosing form's record rather than to a record the block names.</summary>
    public bool OwnedByForm => string.IsNullOrWhiteSpace(OwnerResource);

    public static AttachmentBlock Read(IPublishedElement block, AttachmentSettings settings)
    {
        string? Text(string alias) => block.Value<string>(alias) is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
        return new(Text(HeadingAlias), Text(HelpAlias), Text(OwnerResourceAlias), Text(OwnerKeyAlias), ParsePurposes(Text(PurposesAlias)),
            AttachmentLimits.For(block.Value<int?>(MaxSizeAlias), Text(AllowedTypesAlias), settings), block.Value<bool>(ReadOnlyAlias));
    }

    /// <summary>The purposes a file can be filed under, one per line as the editor wrote them.</summary>
    public static IReadOnlyList<string> ParsePurposes(string? text)
        => text?.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).ToArray() ?? [];
}
