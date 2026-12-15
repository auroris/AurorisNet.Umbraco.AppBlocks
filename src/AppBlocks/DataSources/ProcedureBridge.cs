using System.Data.Common;
using System.Security.Claims;
using AurorisNet.AppBlocks.Forms;

namespace AurorisNet.AppBlocks.DataSources;

/// <summary>Metadata supplied by the optional Code plugin. Revisions include availability and caller rules.</summary>
public interface IProcedureBridge
{
    ProcedureDescription? Describe(string name);
    string RenderFunction(string name, IReadOnlyList<ProcedureBoundArgument> arguments);
}

/// <summary>Scoped execution and authorization of registered procedures.</summary>
public interface IProcedureInvoker
{
    Task<ProcedureResult> InvokeAsync(ProcedureInvocation invocation, CancellationToken cancellationToken = default);
    Task AuthorizeAsync(ProcedureInvocation invocation, CancellationToken cancellationToken = default);
}

public sealed record ProcedureDescription(string Name, string Revision, string? Connection, bool Available, bool IsFunction,
    IReadOnlyList<ProcedureParameterInfo> Parameters, IReadOnlyList<ProcedureColumn> Columns, string? Error = null)
{
    public bool HttpOnly { get; init; }
}
public sealed record ProcedureParameterInfo(string Name, string Kind, bool Input, bool Output, bool Required, bool HasDefault, bool Context, bool RawBody = false);
public sealed record ProcedureColumn(string Name, string Kind);
public sealed record ProcedureBoundArgument(string Name, string Parameter, object? Value);
public sealed record ProcedureResult(IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows, IReadOnlyDictionary<string, object?> Outputs, object? Scalar = null);
public sealed record ProcedureInvocation(string Name, string Operation, string Connection,
    IReadOnlyDictionary<string, object?> Values, IReadOnlyDictionary<string, object?> Arguments, DataSourceUser Caller, ClaimsPrincipal User,
    DbConnection? DbConnection = null, DbTransaction? Transaction = null, bool Deferred = false, string? DataSourceAlias = null, string? Revision = null,
    FormExecutionContext? Context = null, string? Key = null, DataSourceScope? Scope = null);

public sealed class ProcedureBindingException(string message) : Exception(message);
public sealed class ProcedureAccessException(string message) : Exception(message);
public sealed class ProcedureUnavailableException(string message) : Exception(message);
public sealed class ProcedureTimeoutException(string message) : Exception(message);
public sealed class ProcedureRowLimitException(string message) : Exception(message);

public sealed record ProcedureArgument(string Name, string? Literal, BindVariable? Variable = null);
public sealed record ProcedureCallSpec(string Name, IReadOnlyList<ProcedureArgument> Arguments)
{
    public static bool IsProcedure(string? text) => text is not null
        && System.Text.RegularExpressions.Regex.IsMatch(text, @"^\s*PROCEDURE\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public static ProcedureCallSpec? Parse(string? text, SqlUse use, ICollection<string> errors)
    {
        if (!IsProcedure(text)) return null;
        var match = System.Text.RegularExpressions.Regex.Match(text!, @"^\s*PROCEDURE\s+([A-Za-z][A-Za-z0-9_]*)\s*(?:\((.*)\))?\s*$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);
        if (!match.Success) { errors.Add("Enter a complete PROCEDURE name with optional named arguments."); return null; }
        var arguments = new List<ProcedureArgument>();
        var input = match.Groups[2].Value;
        var position = 0;
        var token = new System.Text.RegularExpressions.Regex(@"\G\s*([A-Za-z][A-Za-z0-9_]*)\s*=>\s*('(?:''|[^'])*'|:[A-Za-z][A-Za-z0-9_.]*|[-+]?(?:\d+(?:\.\d+)?|\.\d+)|NULL)\s*(,|$)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        while (position < input.Length && !string.IsNullOrWhiteSpace(input[position..]))
        {
            var part = token.Match(input, position);
            if (!part.Success) { errors.Add("Use named procedure arguments with a literal or supported bind variable."); return null; }
            var name = part.Groups[1].Value;
            var value = part.Groups[2].Value;
            var variable = value.StartsWith(':') ? BindVariable.Parse(value[1..]) : null;
            if (value.StartsWith(':') && (variable is null || variable.Kind is BindVariableKind.Arg or BindVariableKind.UserGroups
                || variable.Kind == BindVariableKind.Field && use != SqlUse.Statement
                || variable.Kind == BindVariableKind.Report && use != SqlUse.RowSource))
            { errors.Add($"The procedure argument {name} uses an unsupported bind variable."); return null; }
            if (arguments.Any(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            { errors.Add($"The procedure argument {name} is specified twice."); return null; }
            arguments.Add(new(name, value.Equals("NULL", StringComparison.OrdinalIgnoreCase) ? null :
                value.StartsWith('\'') ? value[1..^1].Replace("''", "'") : variable is null ? value : null, variable));
            position += part.Length;
            if (part.Groups[3].Value == "," && string.IsNullOrWhiteSpace(input[position..]))
            { errors.Add("A procedure argument must follow the comma."); return null; }
        }
        return new(match.Groups[1].Value, arguments);
    }
}
