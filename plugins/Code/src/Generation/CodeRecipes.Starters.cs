namespace AurorisNet.AppBlocks.Code.Generation;

public static partial class CodeRecipes
{
    /// <summary>A compilable starting point for a file in the site's backing class editor.</summary>
    public static string Starter(string kind, string className)
    {
        if (!IsIdentifier(className)) throw new CodeRecipeException("Choose a valid C# class name.");
        var body = kind switch
        {
            "blank" => $"public sealed class {className}\n{{\n}}",
            "backing" => $$"""
                public sealed class {{className}} : IDataSourceHandler
                {
                    public string Alias => "{{className}}";
                }
                """,
            "policy" => $$"""
                public sealed class {{className}} : IScopedDataSourcePolicy
                {
                    public bool Applies(DataSourceRequest request) => false;
                    public ValueTask<bool> IsAllowedAsync(DataSourceRequest request, CancellationToken ct) => ValueTask.FromResult(false);
                }
                """,
            "variables" => $$"""
                public sealed class {{className}} : IBindVariableProvider
                {
                    public ValueTask<IReadOnlyDictionary<string, object?>?> ResolveAsync(FormExecutionContext context, CancellationToken ct)
                        => ValueTask.FromResult<IReadOnlyDictionary<string, object?>?>(null);
                }
                """,
            "procedurePolicy" => $$"""
                public sealed class {{className}} : AurorisNet.AppBlocks.Procedures.IProcedurePolicy
                {
                    public ValueTask<bool> IsAllowedAsync(AurorisNet.AppBlocks.Procedures.ProcedurePolicyContext context, CancellationToken ct)
                    {
                        if (!context.ProcedureName.Equals("ExampleProcedure", System.StringComparison.OrdinalIgnoreCase))
                            return ValueTask.FromResult(true);
                        return ValueTask.FromResult(!context.User.IsAnonymous);
                    }
                }
                """,
            "form" => $$"""
                public sealed class {{className}} : IFormResource
                {
                    public string Alias => "{{className}}";
                    public string ContractVersion => "1";
                    public IReadOnlyList<FormField> Fields => [];
                    public Task<FormResult> InitializeAsync(FormExecutionContext context, CancellationToken ct) => Task.FromResult(FormResult.Denied());
                    public Task<FormResult> LoadAsync(string key, FormExecutionContext context, CancellationToken ct) => Task.FromResult(FormResult.Denied());
                    public Task<FormResult> CreateAsync(JsonElement input, FormExecutionContext context, CancellationToken ct) => Task.FromResult(FormResult.Denied());
                    public Task<FormResult> UpdateAsync(string key, JsonElement input, string? checksum, FormExecutionContext context, CancellationToken ct) => Task.FromResult(FormResult.Denied());
                    public Task<FormResult> DeleteAsync(string key, string? checksum, FormExecutionContext context, CancellationToken ct) => Task.FromResult(FormResult.Denied());
                }
                """,
            _ => throw new CodeRecipeException("Choose an available starter."),
        };
        return $$"""
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using System.Text.Json;
            using AurorisNet.AppBlocks.DataSources;
            using AurorisNet.AppBlocks.Forms;

            namespace SiteCode;

            {{body}}

            """;
    }
}
