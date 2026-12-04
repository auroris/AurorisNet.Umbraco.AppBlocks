using AurorisNet.AppBlocks.Attachments;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Setup;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Web.Common.ApplicationBuilder;

namespace AurorisNet.AppBlocks.AttachmentsFormComponent;

[ComposeAfter(typeof(AttachmentsComposer))]
public sealed class AttachmentsFormComponentComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder) => builder.AddAttachmentsFormComponent();
}

public static class AttachmentsFormComponentExtensions
{
    private sealed class Registration;

    /// <summary>Registers the Attachments block once for this Umbraco site, after the Attachments plugin's upload store.</summary>
    public static IUmbracoBuilder AddAttachmentsFormComponent(this IUmbracoBuilder builder)
    {
        builder.AddAttachments();
        var services = builder.Services;
        if (services.Any(service => service.ServiceType == typeof(Registration))) return builder;
        builder.AddAppBlocks(blocks =>
        {
            blocks.AllowInBlockGrid(BlockDefinitionKeys.FormsContainerGridKey, BlockDefinitionKeys.AttachmentsAlias, "Content", columnSpanOptions: [12, 8, 6, 4]);
        });
        services.AddSingleton<Registration>();
        var assembly = typeof(AttachmentsFormComponentComposer).Assembly;
        services.AddSingleton(new PackageDefinitions(assembly));
        services.AddControllersWithViews().AddApplicationPart(assembly);
        services.AddAppBlocksTranslations(assembly);
        // Shared with the Tabular form block, so either feature works without the other.
        services.TryAddScoped<BlockOwnerAccess>();
        services.AddScoped<AttachmentAccess>();
        services.AddScoped<AttachmentsPresenter>();
        services.AddScoped<IAppBlockPlugin, AttachmentsBlockPlugin>();
        services.Configure<UmbracoPipelineOptions>(options => options.AddFilter(new UmbracoPipelineFilter("AppBlocks.Attachments")
        {
            PostMapEndpoints = endpoints =>
            {
                var visitor = endpoints.MapGroup("").AddEndpointFilter(VisitorText.ForRequest);
                visitor.MapAttachments();
            },
        }));
        return builder;
    }
}
