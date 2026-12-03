using AurorisNet.AppBlocks.Setup;
using Umbraco.Cms.Web.Common.ApplicationBuilder;
using AurorisNet.AppBlocks.Databases;
using Microsoft.Extensions.DependencyInjection.Extensions;
using AurorisNet.AppBlocks.Blocks;

namespace AurorisNet.AppBlocks.Attachments;

public static class AttachmentsExtensions
{
    private sealed class Registration;

    /// <summary>Registers the Attachments plugin once for this Umbraco site.</summary>
    public static IUmbracoBuilder AddAttachments(this IUmbracoBuilder builder)
    {
        var services = builder.Services;
        if (services.Any(service => service.ServiceType == typeof(Registration))) return builder;
        builder.AddAppBlocks(blocks =>
        {
            blocks.AddAttachmentsDatabase();
            blocks.AllowInBlockGrid(BlockDefinitionKeys.FormsContainerGridKey, BlockDefinitionKeys.AttachmentsAlias, "Content", columnSpanOptions: [12, 8, 6, 4]);
        });
        services.AddSingleton<Registration>();
        var assembly = typeof(AttachmentsComposer).Assembly;
        services.AddSingleton(new PackageDefinitions(assembly));
        services.AddControllersWithViews().AddApplicationPart(assembly);
        services.AddAppBlocksTranslations(assembly);
        builder.AddAttachments(builder.Config);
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

    /// <summary>The record attachments feature: its settings, store and access rules. The endpoints are mapped by <see cref="AttachmentEndpoints.MapAttachments"/>.</summary>
    internal static IUmbracoBuilder AddAttachments(this IUmbracoBuilder builder, IConfiguration configuration)
    {
        builder.Services.AddOptions<AttachmentSettings>().Bind(configuration.GetSection(AttachmentSettings.Section))
            .Validate(options => options.MaxFilesPerOwner >= 0, "Attachments:MaxFilesPerOwner must be at least 0.")
            .Validate(options => options.MaxTotalBytesPerOwner >= 0, "Attachments:MaxTotalBytesPerOwner must be at least 0.")
            .Validate(options => options.RetentionDays >= 0, "Attachments:RetentionDays must be at least 0.")
            .Validate(options => options.PendingLifetimeHours >= 1, "Attachments:PendingLifetimeHours must be at least 1.")
            .Validate(options => options.MaxFileSize >= 1, "Attachments:MaxFileSize must be at least 1.")
            .ValidateOnStart();
        builder.Services.AddScoped<AttachmentStore>();
        builder.Services.AddRecurringBackgroundJob<AttachmentCleanupJob>();
        // Shared with the Tabular form block, so either feature works without the other.
        builder.Services.TryAddScoped<BlockOwnerAccess>();
        builder.Services.AddScoped<AttachmentAccess>();
        // The cleanup job looks at the tables through the setup screen's own check before it touches the store.
        builder.Services.AddSingleton<AttachmentDatabaseSetup>();
        builder.Services.AddSingleton<IDatabaseSetupFeature>(services => services.GetRequiredService<AttachmentDatabaseSetup>());
        return builder;
    }

    /// <summary>
    /// Registers the optional <c>AttachmentsDb</c> store. Uploads use <c>AppBlocksDb</c> by default;
    /// <c>Attachments:Connection</c> can select this separate file or another named connection.
    /// The attachment tables are created in the selected database on first use, when its account may; see the README's database setup.
    /// </summary>
    internal static AppBlocksBuilder AddAttachmentsDatabase(this AppBlocksBuilder connections)
    {
        connections.ConnectionRegistry.TryAddLocalDatabase(AttachmentSettings.SeparateConnection, "Separate uploads database", AttachmentSettings.DefaultDatabaseFile);
        return connections;
    }
}
