using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Blocks;

namespace AurorisNet.AppBlocks.Blocks;

/// <summary>Checks whether a block property may be published before its draft values are used for validation.</summary>
public interface IBlockPublishGuard
{
    /// <summary>A refusal for this property and culture, or null to continue validating the blocks.</summary>
    string? Refusal(IContent page, string propertyAlias, string? culture, IReadOnlyList<BlockValue> draft);
}
