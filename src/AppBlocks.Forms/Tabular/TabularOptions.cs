namespace AurorisNet.AppBlocks.Tabular;

/// <summary>The <c>AppBlocks:Tabular</c> configuration section: the limits every Tabular form block stays within.</summary>
public sealed class TabularOptions
{
    public const string Section = "AppBlocks:Tabular";

    /// <summary>Maximum rows per record when listing or saving. A block's own limit is capped at this value. 1000 unless configured.</summary>
    public int MaxRows { get; set; } = TabularBlock.MaxRowsLimit;
}
