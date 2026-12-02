using Microsoft.Extensions.DependencyInjection.Extensions;
using AurorisNet.AppBlocks.Blocks;

namespace AurorisNet.AppBlocks.Tabular;

public static class TabularExtensions
{
    /// <summary>The Tabular form block's services: its limits, the shared owner resolution and the block's access rules. The endpoints are mapped by <see cref="TabularEndpoints.MapTabular"/>.</summary>
    internal static IUmbracoBuilder AddTabular(this IUmbracoBuilder builder)
    {
        builder.Services.AddOptions<TabularOptions>().Bind(builder.Config.GetSection(TabularOptions.Section))
            .Validate(options => options.MaxRows >= 1, "AppBlocks:Tabular:MaxRows must be at least 1.")
            .ValidateOnStart();
        // Shared with Attachments, so either feature works without the other.
        builder.Services.TryAddScoped<BlockOwnerAccess>();
        builder.Services.TryAddScoped<TabularAccess>();
        return builder;
    }
}
