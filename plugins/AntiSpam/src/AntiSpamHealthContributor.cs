using AurorisNet.AppBlocks.Databases;

namespace AurorisNet.AppBlocks.AntiSpam;

internal sealed class AntiSpamHealthContributor(AntiSpamServices services, AntiSpamHealth health) : IAppBlocksHealthContributor
{
    public string Label => "Anti-spam";
    public Task<IEnumerable<string>> ProblemsAsync(CancellationToken ct) => Task.FromResult(services.All
        .Select(service => health.Current(service.Alias) is { } problem ? $"{service.Name}: {problem.Message}" : null).OfType<string>());
}
