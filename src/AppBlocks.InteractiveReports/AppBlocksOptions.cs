namespace AurorisNet.AppBlocks.InteractiveReports;

public sealed class AppBlocksOptions
{
    public const string Section = "AppBlocks";
    /// <summary>Additional User Group aliases granted report administration, alongside Administrators and Interactive Reports Administrator.</summary>
    public string[] ReportAdministratorGroups { get; set; } = [];
    /// <summary>Allows a report block to select a system connection for its own SQL.</summary>
    public bool AllowSystemConnectionsInReportBlocks { get; set; }
    public bool IncludeBackOfficeReports { get; set; }
}
