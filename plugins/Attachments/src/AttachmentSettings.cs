namespace AurorisNet.AppBlocks.Attachments;

/// <summary>
/// The <c>Attachments</c> configuration section: the connection whose database keeps the files, and the limits
/// every Attachments block stays within. A block may narrow a limit on its page and never widen it.
/// </summary>
public sealed class AttachmentSettings
{
    public const string Section = "Attachments";

    /// <summary>Uploads share the application database unless the site selects a separate store.</summary>
    public const string DefaultConnection = AurorisNet.AppBlocks.Connections.ConnectionCatalog.ApplicationConnection;
    public const string SeparateConnection = AurorisNet.AppBlocks.Connections.ConnectionCatalog.AttachmentsConnection;
    /// <summary>The filename used when the optional separate upload store is selected.</summary>
    public const string DefaultDatabaseFile = AurorisNet.AppBlocks.Connections.ConnectionCatalog.AttachmentsDatabaseFile;

    /// <summary>A registered connection (see the README's application databases). Its database receives the two attachment tables on first use.</summary>
    public string Connection { get; set; } = DefaultConnection;

    /// <summary>The largest file any block accepts, in bytes. 25 MB unless configured.</summary>
    public long MaxFileSize { get; set; } = 25L * 1024 * 1024;

    /// <summary>Extensions such as <c>.pdf</c> every block is limited to. Empty allows any; a block then chooses its own.</summary>
    public List<string> AllowedExtensions { get; set; } = [];

    /// <summary>How many days a removed file stays before an administrator's purge deletes its rows. The purge takes another value when asked.</summary>
    public int RetentionDays { get; set; } = 30;

    /// <summary>
    /// How many hours a file uploaded before its form's record was saved waits for that save. An hourly Umbraco job and
    /// pending-file requests delete those older than this. 24 unless configured.
    /// </summary>
    public int PendingLifetimeHours { get; set; } = 24;

    /// <summary>Maximum number of active files permitted per record or pending submission. 50 unless configured.</summary>
    public int MaxFilesPerOwner { get; set; } = 50;

    /// <summary>Maximum combined bytes of active files permitted per record or pending submission. 100 MB unless configured.</summary>
    public long MaxTotalBytesPerOwner { get; set; } = 100L * 1024 * 1024;

    /// <summary>
    /// Whether anonymous visitors may upload pending files before submitting a form that has an Anti-spam block.
    /// Off by default so anonymous uploads cannot bypass Anti-spam checks.
    /// </summary>
    public bool AllowAnonymousPendingWithAntiSpam { get; set; }

    public string ConnectionName => string.IsNullOrWhiteSpace(Connection) ? DefaultConnection : Connection.Trim();
}
