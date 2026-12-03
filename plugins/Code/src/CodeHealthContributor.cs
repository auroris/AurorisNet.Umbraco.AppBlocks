using AurorisNet.AppBlocks.Databases;

namespace AurorisNet.AppBlocks.Code;

internal sealed class CodeHealthContributor(CodeCompilation compilation) : IAppBlocksHealthContributor
{
    public string Label => "C# code";
    public Task<IEnumerable<string>> ProblemsAsync(CancellationToken ct) => Task.FromResult<IEnumerable<string>>(
        compilation.Status is { Attempted: not null, Succeeded: false }
            ? ["Compilation failed. Open Settings → AppBlocks → C# code for compiler diagnostics."] : []);
}
