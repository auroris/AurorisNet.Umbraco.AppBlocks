using AurorisNet.AppBlocks.Setup;
using AurorisNet.AppBlocks.Databases;
using AurorisNet.AppBlocks.Blocks;

namespace AurorisNet.AppBlocks.Attachments;

public static class AttachmentsExtensions
{
    private sealed class Registration;

    /// <summary>Registers the Attachments plugin once for this Umbraco site: the upload store without the block, which <c>AppBlocks.AttachmentsFormComponent</c> adds.</summary>
    public static IUmbracoBuilder AddAttachments(this IUmbracoBuilder builder)
    {
        var services = builder.Services;
        if (services.Any(service => service.ServiceType == typeof(Registration))) return builder;
        builder.AddAppBlocks(blocks => blocks.AddAttachmentsDatabase());
        services.AddSingleton<Registration>();
        var assembly = typeof(AttachmentsComposer).Assembly;
        services.AddControllersWithViews().AddApplicationPart(assembly);
        services.AddAppBlocksTranslations(assembly);
        builder.AddAttachments(builder.Config);
        return builder;
    }

    /// <summary>The record attachments store: its settings, the store, its cleanup job and its database setup.</summary>
    internal static IUmbracoBuilder AddAttachments(this IUmbracoBuilder builder, IConfiguration configuration)
    {
        builder.Services.AddOptions<AttachmentSettings>().Bind(configuration.GetSection(AttachmentSettings.Section))
            .Configure<Microsoft.Extensions.Options.IOptions<Umbraco.Cms.Core.Configuration.Models.ContentSettings>>((options, content) => options.Content = content.Value)
            .Validate(options => options.MaxFilesPerOwner >= 0, "Attachments:MaxFilesPerOwner must be at least 0.")
            .Validate(options => options.MaxTotalBytesPerOwner >= 0, "Attachments:MaxTotalBytesPerOwner must be at least 0.")
            .Validate(options => options.MaxStoredBytesPerOwner is null or >= 0, "Attachments:MaxStoredBytesPerOwner must be at least 0.")
            .Validate(options => options.RetentionDays >= 0, "Attachments:RetentionDays must be at least 0.")
            .Validate(options => options.PendingLifetimeHours >= 1, "Attachments:PendingLifetimeHours must be at least 1.")
            .Validate(options => options.MaxFileSize >= 1, "Attachments:MaxFileSize must be at least 1.")
            .ValidateOnStart();
        builder.Services.AddScoped<AttachmentStore>();
        // The forms layer tells it about created and deleted records, so their files follow them.
        builder.Services.AddScoped<IAttachmentRecordEvents, AttachmentRecordEvents>();
        builder.Services.AddRecurringBackgroundJob<AttachmentCleanupJob>();
        // The cleanup job looks at the tables through the setup screen's own check before it touches the store.
        builder.Services.AddSingleton<AttachmentDatabaseSetup>();
        builder.Services.AddSingleton<IDatabaseSetupFeature>(services => services.GetRequiredService<AttachmentDatabaseSetup>());
        // Removed files past the retention, and the purge, on the Application blocks health check.
        builder.Services.AddScoped<IAppBlocksHealthContributor, AttachmentRetentionHealthContributor>();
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
