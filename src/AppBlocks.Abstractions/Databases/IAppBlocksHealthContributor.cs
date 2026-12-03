namespace AurorisNet.AppBlocks.Databases;

/// <summary>One line of the Application blocks health check. An empty answer reads as ready.</summary>
public interface IAppBlocksHealthContributor
{
    string Label { get; }
    Task<IEnumerable<string>> ProblemsAsync(CancellationToken ct);
}
