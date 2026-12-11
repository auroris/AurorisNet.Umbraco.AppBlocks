namespace AurorisNet.AppBlocks.DataSources;

/// <summary>Companion definition types whose published URL segment comes from their content key.</summary>
public sealed class KeySegmentContentTypes
{
    private readonly HashSet<string> aliases = new(StringComparer.Ordinal);

    public void Add(string alias)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(alias);
        aliases.Add(alias);
    }

    internal bool Contains(string alias) => aliases.Contains(alias);
}
