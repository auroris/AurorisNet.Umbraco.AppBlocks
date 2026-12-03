namespace AurorisNet.AppBlocks.DataSources;

/// <summary>The dialect, SQL text and parameter names of the last command prepared during a data-source preview.</summary>
public sealed class SqlPreviewTrace
{
    public IReadOnlyList<string> Statement { get; set; } = [];
}
