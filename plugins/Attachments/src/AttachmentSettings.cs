using Umbraco.Cms.Core.Configuration.Models;
using Umbraco.Extensions;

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

    /// <summary>Extensions such as <c>.pdf</c> every block is limited to. Empty uses the default exclusions for executable and script files.</summary>
    public List<string> AllowedExtensions { get; set; } = [];

    internal ContentSettings Content { get; set; } = new();

    private static readonly HashSet<string> Executables = new(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".msi", ".msp", ".com", ".bat", ".cmd", ".ps1", ".psm1", ".psd1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".scr", ".dll", ".hta", ".lnk", ".sh" };

    /// <summary>Whether an extension may be uploaded to the site. An explicit attachment allowlist replaces the default policy.</summary>
    public bool AllowsExtension(string extension)
    {
        var suffix = extension.TrimStart('.');
        return AllowedExtensions.Count > 0
            ? AllowedExtensions.Any(entry => suffix.Equals(entry.TrimStart('.'), StringComparison.OrdinalIgnoreCase))
            : !Executables.Contains("." + suffix) && Content.IsFileAllowedForUpload(suffix);
    }

    /// <summary>How many days a removed file stays before an administrator's purge deletes its rows. The purge takes another value when asked.</summary>
    public int RetentionDays { get; set; } = 30;

    /// <summary>
    /// How many hours a file uploaded before its form's record was saved waits for that save. An hourly Umbraco job and
    /// pending-file requests delete those older than this. 24 unless configured.
    /// </summary>
    public int PendingLifetimeHours { get; set; } = 24;

    /// <summary>Maximum number of active files permitted per record or signed-in pending uploader (per submission for anonymous files). 50 unless configured.</summary>
    public int MaxFilesPerOwner { get; set; } = 50;

    /// <summary>Maximum combined bytes of active files permitted per record or signed-in pending uploader (per submission for anonymous files). 100 MB unless configured.</summary>
    public long MaxTotalBytesPerOwner { get; set; } = 100L * 1024 * 1024;

    /// <summary>
    /// Maximum combined bytes stored per record or signed-in pending uploader, with the removed files an administrator has not
    /// purged yet. Unset, twice <see cref="MaxTotalBytesPerOwner"/>, so a file can be replaced many times before the limit is met.
    /// Zero disables it.
    /// </summary>
    public long? MaxStoredBytesPerOwner { get; set; }

    internal long StoredBytesLimit => MaxStoredBytesPerOwner
        ?? (MaxTotalBytesPerOwner <= 0 ? 0 : MaxTotalBytesPerOwner > long.MaxValue / 2 ? long.MaxValue : MaxTotalBytesPerOwner * 2);

    /// <summary>
    /// Whether anonymous visitors may upload pending files before submitting a form that has an Anti-spam block.
    /// Off by default so anonymous uploads cannot bypass Anti-spam checks.
    /// </summary>
    public bool AllowAnonymousPendingWithAntiSpam { get; set; }

    /// <summary>Maximum stored anonymous pending uploads, including removed links awaiting cleanup.</summary>
    public int MaxAnonymousPendingFiles { get; set; } = 500;
    public long MaxAnonymousPendingBytes { get; set; } = 1024L * 1024 * 1024;

    public string ConnectionName => string.IsNullOrWhiteSpace(Connection) ? DefaultConnection : Connection.Trim();
}
