using AurorisNet.AppBlocks.Databases;

namespace AurorisNet.AppBlocks.Code;

internal sealed class CodeHealthContributor(CodeCompilation compilation) : IAppBlocksHealthContributor
{
    public string Label => "Procedures & C#";
    public async Task<IEnumerable<string>> ProblemsAsync(CancellationToken ct)
    {
        await compilation.CheckUncompiledPoliciesAsync(ct);
        var problems = new List<string>();
        if (!compilation.CanCompile && compilation.Folder.Files().Count > 0)
            problems.Add(compilation.Availability.Reason ?? "The C# compiler is unavailable.");
        if (compilation.Status is { Attempted: not null, Succeeded: false })
            problems.Add("Compilation failed. Open Settings → AppBlocks → Procedures & C# for compiler diagnostics.");
        problems.AddRange(compilation.UncompiledPolicyProblems().Select(problem => problem.Message));
        problems.AddRange(compilation.CurrentGeneration.UnusablePolicies);
        return problems;
    }
}
