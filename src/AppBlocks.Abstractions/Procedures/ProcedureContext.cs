using System.Data.Common;
using System.Security.Claims;
using System.Text.Json;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;

namespace AurorisNet.AppBlocks.Procedures;

/// <summary>A deliberate, visitor-safe validation error from a procedure.</summary>
public sealed class ProcedureRefusal(string message, string? field = null) : Exception(message)
{
    public string? Field { get; } = field;
}

public interface IProcedurePolicy
{
    ValueTask<bool> IsAllowedAsync(ProcedurePolicyContext context, CancellationToken ct);
}

public sealed record ProcedurePolicyContext(string ProcedureName, string Operation, string? DataSourceAlias,
    DataSourceUser User, ClaimsPrincipal Principal, IReadOnlyDictionary<string, object?> Arguments, HttpContext? Http,
    bool Deferred = false)
{
    public FormExecutionContext? Form { get; init; }
    public string? Key { get; init; }
    public DataSourceScope? Scope { get; init; }
}

/// <summary>The caller and database available during one procedure invocation.</summary>
public sealed class ProcedureContext(
    string procedureName, ClaimsPrincipal principal, DataSourceUser user, string method,
    IReadOnlyDictionary<string, string> routeValues, HttpContext? http, JsonElement? body,
    Func<string?, CancellationToken, Task<ProcedureConnection>> openConnection) : IAsyncDisposable
{
    private readonly List<ProcedureConnection> leases = [];
    public string ProcedureName { get; } = procedureName;
    public ClaimsPrincipal Principal { get; } = principal;
    public DataSourceUser User { get; } = user;
    public string Method { get; } = method;
    public IReadOnlyDictionary<string, string> RouteValues { get; } = routeValues;
    public HttpContext? Http { get; } = http;
    public JsonElement? Body { get; } = body;
    public string? DataSourceAlias { get; init; }
    public string? Operation { get; init; }
    public FormExecutionContext? Form { get; init; }
    public string? Key { get; init; }
    public DataSourceScope? Scope { get; init; }
    public IReadOnlyList<string> MemberGroups => User.MemberGroupNames;
    public string MemberGroupsCsv => GroupList(User);

    public static string GroupList(DataSourceUser user)
        => string.Join(',', user.MemberGroupNames.Order(StringComparer.Ordinal).Select(group =>
            group.IndexOfAny([',', '"', '\r', '\n']) < 0 ? group : "\"" + group.Replace("\"", "\"\"") + "\""));

    public async Task<ProcedureConnection> OpenConnectionAsync(string? name = null, CancellationToken ct = default)
    {
        var lease = await openConnection(name, ct);
        lock (leases) leases.Add(lease);
        return lease;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var lease in leases) await lease.DisposeAsync();
        leases.Clear();
    }
}

/// <summary>Disposing a borrowed lease leaves the enclosing form's connection and transaction open.</summary>
public sealed class ProcedureConnection(DbConnection connection, DbTransaction? transaction, bool ownsConnection,
    int commandTimeoutSeconds, Action<DbCommand>? configure = null) : IAsyncDisposable
{
    private int disposed;
    public DbConnection Connection { get; } = connection;
    public DbTransaction? Transaction { get; } = transaction;

    public DbCommand CreateCommand(string? sql = null)
    {
        ObjectDisposedException.ThrowIf(disposed != 0, this);
        var command = Connection.CreateCommand();
        command.Transaction = Transaction;
        command.CommandTimeout = commandTimeoutSeconds;
        if (sql is not null) command.CommandText = sql;
        configure?.Invoke(command);
        return command;
    }

    public DbParameter AddParameter(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
        return parameter;
    }

    public ValueTask DisposeAsync()
        => Interlocked.Exchange(ref disposed, 1) == 0 && ownsConnection ? Connection.DisposeAsync() : ValueTask.CompletedTask;
}
