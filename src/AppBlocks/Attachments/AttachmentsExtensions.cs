using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.Databases;
using Microsoft.Extensions.DependencyInjection.Extensions;
using AurorisNet.AppBlocks.Blocks;

namespace AurorisNet.AppBlocks.Attachments;

public static class AttachmentsExtensions
{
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
        return connections.AddConnection(AttachmentSettings.SeparateConnection,
            provider => provider.GetRequiredService<ConnectionCatalog>().Openable(AttachmentSettings.SeparateConnection));
    }
}
