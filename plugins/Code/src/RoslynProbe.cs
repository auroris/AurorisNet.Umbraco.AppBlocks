using System.Reflection;
using System.Runtime.CompilerServices;

namespace AurorisNet.AppBlocks.Code;

/// <summary>The compiler's availability in this host.</summary>
public sealed record RoslynAvailability(bool Available, Version? Version, string? Reason);

internal interface ICodeCompiler
{
    RoslynOutput Compile(string assemblyName, IReadOnlyList<(string Path, string Text)> sources, Func<string, string> relative, CancellationToken ct);
}

internal static class RoslynProbe
{
    internal static RoslynAvailability Check(IConfiguration config, ILogger logger)
    {
        var configured = config.GetValue<bool?>("AppBlocks:Code:CSharp");
        var legacy = config.GetValue<bool?>("AppBlocks:EnableRuntimeCompilation");
        if (configured is null && legacy is not null)
            logger.LogWarning("AppBlocks:EnableRuntimeCompilation is obsolete. Configure AppBlocks:Code:CSharp instead.");
        if (configured == false || configured is null && legacy == false)
            return new(false, null, "C# compilation is turned off in configuration (AppBlocks:Code:CSharp).");
        Version? version = null;
        try
        {
            var common = Assembly.Load(new AssemblyName("Microsoft.CodeAnalysis"));
            var csharp = Assembly.Load(new AssemblyName("Microsoft.CodeAnalysis.CSharp"));
            version = csharp.GetName().Version;
            if (version < new Version(5, 0) || common.GetName().Version < new Version(5, 0))
                return new(false, version, "C# compilation requires Microsoft.CodeAnalysis and Microsoft.CodeAnalysis.CSharp 5.0.0 or later.");
            var compiler = CreateCompiler();
            var result = compiler.Compile("AppBlocks.Probe", [("Probe.cs", "public class Probe {}")], p => p, CancellationToken.None);
            if (result.Image is null) return new(false, version, "The C# compiler could not compile a test class: " + string.Join(" ", result.Diagnostics.Select(d => d.Message)));
            return new(true, version, null);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return new(false, version, "The C# compiler could not be loaded or used. Install compatible Microsoft.CodeAnalysis and Microsoft.CodeAnalysis.CSharp 5.0.0 or later. " + error.GetBaseException().Message);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static ICodeCompiler CreateCompiler() => new RoslynCompiler();

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static string Rename(string source, string oldName, string newName)
        => RoslynCompiler.Rename(source, oldName, newName);
}
