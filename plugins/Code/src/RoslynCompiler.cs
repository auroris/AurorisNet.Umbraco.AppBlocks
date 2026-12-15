using System.Globalization;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AurorisNet.AppBlocks.Code;

/// <summary>One compiler message, with the file below the C# folder and a 1-based line and column; no file for one about the whole compilation.</summary>
public sealed record CodeDiagnostic(string Severity, string Id, string Message, string? File = null, int Line = 0, int Column = 0)
{
    public const string Error = "error", Warning = "warning", Info = "info";
    public bool IsError => Severity == Error;
}

/// <summary>What one compilation made: the assembly image and its symbols when it succeeded, and the messages either way.</summary>
internal sealed record RoslynOutput(byte[]? Image, byte[]? Symbols, IReadOnlyList<CodeDiagnostic> Diagnostics, Func<string, (string? File, int Line)?> Locate);

/// <summary>The Roslyn compiler shipped by the optional Code plugin.</summary>
internal sealed class RoslynCompiler : ICodeCompiler
{
    internal static string Rename(string source, string oldName, string newName)
    {
        if (!SyntaxFacts.IsValidIdentifier(newName)) throw new ArgumentException("Enter a valid C# class name.");
        var tree = CSharpSyntaxTree.ParseText(source);
        var compilation = CSharpCompilation.Create("Rename", [tree],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)], Options);
        var model = compilation.GetSemanticModel(tree);
        var root = tree.GetRoot();
        var declarations = root.DescendantNodes().OfType<ClassDeclarationSyntax>()
            .Where(c => c.Identifier.ValueText == oldName).ToArray();
        if (declarations.Length != 1) throw new InvalidOperationException("The procedure class could not be identified uniquely.");
        var declaration = declarations[0];
        var symbol = model.GetDeclaredSymbol(declaration);
        var tokens = new List<SyntaxToken> { declaration.Identifier };
        tokens.AddRange(declaration.Members.OfType<ConstructorDeclarationSyntax>().Select(c => c.Identifier));
        tokens.AddRange(declaration.Members.OfType<DestructorDeclarationSyntax>().Select(c => c.Identifier));
        foreach (var name in root.DescendantNodes().OfType<IdentifierNameSyntax>().Where(n => n.Identifier.ValueText == oldName))
            if (SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(name).Symbol, symbol))
                tokens.Add(name.Identifier);
        return root.ReplaceTokens(tokens, (token, _) => SyntaxFactory.Identifier(token.LeadingTrivia, newName, token.TrailingTrivia)).ToFullString();
    }

    public const string Package = "Microsoft.CodeAnalysis.CSharp";
    /// <summary>What the Web SDK adds to a site's own C#, so a file compiles here as it would in the site project.</summary>
    internal const string ImplicitUsings = """
        global using System;
        global using System.Collections.Generic;
        global using System.IO;
        global using System.Linq;
        global using System.Net.Http;
        global using System.Threading;
        global using System.Threading.Tasks;
        global using Microsoft.AspNetCore.Builder;
        global using Microsoft.AspNetCore.Hosting;
        global using Microsoft.AspNetCore.Http;
        global using Microsoft.AspNetCore.Routing;
        global using Microsoft.Extensions.Configuration;
        global using Microsoft.Extensions.DependencyInjection;
        global using Microsoft.Extensions.Hosting;
        global using Microsoft.Extensions.Logging;
        """;

    private static readonly CSharpCompilationOptions Options = new(OutputKind.DynamicallyLinkedLibrary,
        nullableContextOptions: NullableContextOptions.Enable, optimizationLevel: OptimizationLevel.Release,
        specificDiagnosticOptions: new[] { "CS1701", "CS1702", "CS1705" }.ToDictionary(id => id, _ => ReportDiagnostic.Suppress));
    private readonly Dictionary<string, MetadataReference?> references = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock gate = new();

    public RoslynOutput Compile(string assemblyName, IReadOnlyList<(string Path, string Text)> sources, Func<string, string> relative, CancellationToken ct)
    {
        var trees = sources.Prepend((Path: "", Text: ImplicitUsings)).Select(source =>
            CSharpSyntaxTree.ParseText(source.Text, path: source.Path, encoding: Encoding.UTF8, cancellationToken: ct));
        var compilation = CSharpCompilation.Create(assemblyName, trees, References(), Options);
        using var image = new MemoryStream();
        using var symbols = new MemoryStream();
        var result = compilation.Emit(image, symbols, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb), cancellationToken: ct);
        var diagnostics = result.Diagnostics.Where(d => !d.IsSuppressed && d.Severity != DiagnosticSeverity.Hidden)
            .Select(d => Diagnostic(d, relative)).OrderBy(d => d.File, StringComparer.Ordinal).ThenBy(d => d.Line).ThenBy(d => d.Column).ToArray();
        (string?, int)? Locate(string name)
        {
            var location = compilation.GetTypeByMetadataName(name)?.Locations.FirstOrDefault(l => l.IsInSource);
            return location?.GetLineSpan() is { Path.Length: > 0 } span ? (relative(span.Path), span.StartLinePosition.Line + 1) : null;
        }
        return new(result.Success ? image.ToArray() : null, result.Success ? symbols.ToArray() : null, diagnostics, Locate);
    }

    private static CodeDiagnostic Diagnostic(Diagnostic diagnostic, Func<string, string> relative)
    {
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        if (diagnostic.Id == "CS0246" && message.Contains("'AppBlocks'", StringComparison.Ordinal)
            || diagnostic.Id == "CS0234" && (message.Contains("namespace 'AppBlocks'", StringComparison.Ordinal)
                || message.Contains("namespace 'AppBlocks.", StringComparison.Ordinal)))
            message += " AppBlocks namespaces now start with AurorisNet.AppBlocks. Update the using directive or qualified type name.";
        var span = diagnostic.Location.GetLineSpan();
        var file = string.IsNullOrEmpty(span.Path) ? null : relative(span.Path);
        return new(diagnostic.Severity.ToString().ToLowerInvariant(), diagnostic.Id, message, file,
            file is null ? 0 : span.StartLinePosition.Line + 1, file is null ? 0 : span.StartLinePosition.Character + 1);
    }

    // Follow the host's loaded assemblies without retaining previous collectible generations.
    private IReadOnlyList<MetadataReference> References()
    {
        var paths = AppDomain.CurrentDomain.GetAssemblies()
            .Where(assembly => !assembly.IsDynamic && AssemblyLoadContext.GetLoadContext(assembly) is { IsCollectible: false } && assembly.Location.Length > 0)
            .Select(assembly => assembly.Location)
            .Concat(((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))?.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries) ?? [])
            .DistinctBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase);
        var result = new List<MetadataReference>();
        lock (gate)
        {
            foreach (var path in paths)
            {
                if (!references.TryGetValue(path, out var reference))
                {
                    try
                    {
                        using var stream = File.OpenRead(path);
                        using var reader = new PEReader(stream);
                        if (reader.HasMetadata) reference = MetadataReference.CreateFromFile(path);
                    }
                    catch (Exception error) when (error is IOException or BadImageFormatException or UnauthorizedAccessException) { }
                    references[path] = reference;
                }
                if (reference is not null) result.Add(reference);
            }
        }
        return result;
    }
}
