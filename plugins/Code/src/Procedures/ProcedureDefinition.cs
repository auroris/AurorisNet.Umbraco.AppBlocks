using System.Text.Json.Serialization;

namespace AurorisNet.AppBlocks.Procedures;

public sealed class ProcedureOptions
{
    public const string Section = "AppBlocks:Procedures";
    public int MaxBodyBytes { get; set; } = 1048576;
    public int CommandTimeoutSeconds { get; set; } = 30;
}

internal enum ProcedureLocation { Database, CSharp }
internal enum ProcedureMethod { Get, Post }
internal enum ProcedureResponse { Auto, Collection, Single, None }
internal enum ProcedureCallers { Anonymous, SignedIn, MemberGroups }
internal enum ParameterSource { Path, Query, Body, Context, DataSource, Output }
internal enum ProcedureDirection { In, Out, InOut }
internal sealed partial record ProcedureParameter(string Name, ParameterSource Source, string Kind,
    ProcedureDirection Direction, bool Required, bool HasDefault);
internal sealed partial record ProcedureColumn(string Name, string Kind);
internal sealed record ProcedureDefinition
{
    public required string Name { get; init; }
    public required ProcedureLocation Location { get; init; }
    public string? Route { get; init; }
    public ProcedureMethod? Method { get; init; }
    public ProcedureResponse Response { get; init; }
    [JsonPropertyName("maxRows")]
    public int MaximumRows { get; init; } = 1000;
    public ProcedureCallers? Callers { get; init; }
    public IReadOnlyList<string> MemberGroups { get; init; } = [];
    public bool AllowAnonymousPost { get; init; }
    public string? Connection { get; init; }
    public string? Schema { get; init; }
    public string? ObjectName { get; init; }
    public string? ObjectKind { get; init; }
    public string? Dialect { get; init; }
    public string? IdentityArguments { get; init; }
    public string? CodePath { get; init; }
    public string? SourceSha256 { get; init; }
    public string? CatalogSha256 { get; init; }
    public string? DeployedSource { get; init; }
    public string? PendingSource { get; init; }
    // A staged replacement can survive an interrupted content rewrite. Only its original can resume it.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RenameFromRevision { get; init; }
    public IReadOnlyList<ProcedureParameter> Parameters { get; init; } = [];
    public IReadOnlyList<ProcedureColumn> Columns { get; init; } = [];
    public Guid CreatedBy { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public Guid UpdatedBy { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

internal sealed record ProcedureResult(IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows,
    IReadOnlyDictionary<string, object?> Outputs, bool HasRowSet, bool IsSequence = false, object? Scalar = null, IResult? Custom = null);
internal sealed class ProcedureLimitException() : Exception("The result exceeds the row limit.");
internal sealed class ProcedureBindingException(string field, string message) : Exception(message)
{
    public string Field { get; } = field;
    public Dictionary<string, string[]> Errors { get; } = new(StringComparer.OrdinalIgnoreCase) { [field] = [message] };

    public static void Add(ref ProcedureBindingException? errors, string name, string message)
    {
        errors ??= new(name, message);
        errors.Errors[name] = [message];
    }
}
internal sealed class ProcedureConflictException(string message) : Exception(message);
