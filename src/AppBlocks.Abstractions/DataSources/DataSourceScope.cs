namespace AurorisNet.AppBlocks.DataSources;

/// <summary>The rows that belong to one parent record: those whose <paramref name="Field"/> holds the parent's key, given as text.</summary>
public sealed record DataSourceScope(string Field, string Value);
