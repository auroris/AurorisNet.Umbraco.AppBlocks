using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.Databases;
using AurorisNet.AppBlocks.DataSources;
using Microsoft.Data.Sqlite;

namespace AurorisNet.AppBlocks.SqlWorkspace;

/// <summary>What the editor asks to run.</summary>
/// <param name="Id">Names the run, so that <c>cancel</c> can stop it.</param>
/// <param name="From">Where the selection starts in <paramref name="Sql"/>. The same place as <paramref name="To"/> runs the statement there.</param>
/// <param name="Samples">Values for bind variables by name, such as <c>:PARAM.region</c>. A null value binds NULL.</param>
/// <param name="Rows">The most rows to read from each result.</param>
/// <param name="Seconds">How long each statement may run.</param>
/// <param name="Trial">Run everything in one transaction and roll it back.</param>
/// <param name="Confirmed">Run an UPDATE or DELETE that has no WHERE.</param>
public sealed record SqlRunRequest(Guid Id, string Connection, string Sql, int From, int To,
    Dictionary<string, string?>? Samples = null, int Rows = SqlRunRequest.DefaultRows, int Seconds = SqlRunRequest.DefaultSeconds,
    bool Trial = false, bool Confirmed = false)
{
    public const int DefaultRows = 500, MaxRows = 10_000, DefaultSeconds = 30, MaxSeconds = 3600;

    /// <summary>Without the SQL and its values: MVC writes an action's arguments to the log when tracing is on, and this is what it writes.</summary>
    public override string ToString() => $"{nameof(SqlRunRequest)} {{ {nameof(Connection)} = {Connection} }}";
}

/// <summary>A query that is to become a data source.</summary>
public sealed record SqlCheckRequest(string Connection, string Sql)
{
    /// <summary>Without the SQL, as <see cref="SqlRunRequest.ToString"/>.</summary>
    public override string ToString() => $"{nameof(SqlCheckRequest)} {{ {nameof(Connection)} = {Connection} }}";
}

/// <summary>A bind variable the statements use.</summary>
/// <param name="Value">What it binds when no sample is given: a fact about the signed-in User, or the time. Null for one that needs a sample.</param>
/// <param name="Automatic">Whether it has such a value, so the run need not ask.</param>
internal sealed record SqlVariable(string Name, string? Value, bool Automatic);

/// <param name="Number">Whether the column holds numbers, which are shown aligned to the right.</param>
internal sealed record SqlColumn(string Name, string Type, bool Number);

/// <summary>One result's rows, each value as the text to show; null is NULL.</summary>
/// <param name="More">Whether the database had more rows than were read.</param>
internal sealed record SqlRows(IReadOnlyList<SqlColumn> Columns, IReadOnlyList<string?[]> Rows, bool More);

/// <param name="Line">The line in the editor the statement starts on, from 1.</param>
/// <param name="Affected">How many rows it wrote, when the database says.</param>
/// <param name="ErrorLine">The line in the editor the database's message is about, when it says.</param>
internal sealed record SqlOutcome(string Text, int Line, IReadOnlyList<SqlRows> Results, long? Affected, long Milliseconds, string? Error = null, int? ErrorLine = null)
{
    /// <summary>Whether the statement only read, so there is nothing to record about it.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool OnlyReads { get; init; }
}

/// <summary>What a run did, or what it needs first. Nothing has run while <see cref="Missing"/> is true or <see cref="Unfiltered"/> has a statement.</summary>
/// <param name="Variables">The bind variables of the statements, in the order they appear.</param>
/// <param name="Missing">A variable needs a sample value before anything runs.</param>
/// <param name="Unfiltered">The UPDATE and DELETE statements with no WHERE, to be confirmed before anything runs.</param>
/// <param name="RolledBack">Whether the changes were rolled back: a trial, or a transaction the statements left open.</param>
/// <param name="Error">What kept the run from starting or ending as asked.</param>
internal sealed record SqlRunResult(IReadOnlyList<SqlVariable> Variables, IReadOnlyList<SqlOutcome> Outcomes, bool Missing = false,
    IReadOnlyList<string>? Unfiltered = null, bool Cancelled = false, bool RolledBack = false, string? Error = null);

/// <summary>The runs in progress on this server, so that one request can cancel another.</summary>
internal sealed class SqlRuns
{
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> running = new();

    public CancellationTokenSource Start(Guid id, CancellationToken ct)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(ct);
        return running.TryAdd(id, source) ? source : throw new ArgumentException("This run has already started.");
    }

    public bool Cancel(Guid id)
    {
        if (!running.TryGetValue(id, out var source)) return false;
        try { source.Cancel(); return true; }
        catch (ObjectDisposedException) { return false; }
    }

    public void End(Guid id) { if (running.TryRemove(id, out var source)) source.Dispose(); }
}

/// <summary>Runs what an administrator typed, on one connection that is closed, with no transaction left open, when the run ends.</summary>
internal sealed partial class SqlRunner(IApplicationConnectionFactory connections, ConnectionCatalog catalog, SqlRuns runs)
{
    private const int MaxText = 4000, MaxBytes = 64;
    private const string Cursor = "DECLARE appblocks_rows NO SCROLL CURSOR FOR ";

    public async Task<SqlRunResult> RunAsync(SqlRunRequest request, DataSourceUser user, CancellationToken ct)
    {
        if (request.Rows is < 1 or > SqlRunRequest.MaxRows) return Refuse($"Rows can be 1 to {SqlRunRequest.MaxRows}.");
        if (request.Seconds is < 1 or > SqlRunRequest.MaxSeconds) return Refuse($"Seconds can be 1 to {SqlRunRequest.MaxSeconds}.");
        var sql = request.Sql;
        DatabaseDialect kind;
        try { kind = connections.Dialect(request.Connection); }
        catch (Exception error) when (error is not OperationCanceledException) { return Refuse(Describe(error, request.Connection)); }
        var dialect = SqlDialect.For(kind)!;
        var oracle = kind is DatabaseDialect.Oracle or DatabaseDialect.Oracle11g;
        var statements = SqlScript.Choose(sql, request.From, request.To, kind);
        if (statements.Count == 0) return Refuse("There is no statement here.");

        var errors = new List<string>();
        var templates = statements.Select(statement => statement.Defines && kind != DatabaseDialect.SqlServer ? null : Parse(statement, dialect, errors)).ToArray();
        if (errors.Count > 0) return Refuse(string.Join("\n", errors));
        var current = new BindVariableValues(user, null, DateTimeOffset.Now, null);
        var variables = templates.SelectMany(template => template?.Variables ?? []).Distinct().ToArray();
        var shown = variables.Select(variable => Show(variable, current)).ToArray();
        var samples = new Dictionary<string, string?>(request.Samples ?? [], StringComparer.OrdinalIgnoreCase);
        SqlRunResult Need(bool missing = false, IReadOnlyList<string>? unfiltered = null, string? error = null) => new(shown, [], missing, unfiltered, Error: error);
        if (shown.Any(variable => !variable.Automatic && !samples.ContainsKey(variable.Name))) return Need(missing: true);
        foreach (var variable in variables)
            if (variable.Kind is BindVariableKind.Now or BindVariableKind.NowUtc && samples.GetValueOrDefault(variable.ToString()) is { } text
                && !DateTime.TryParse(text, CultureInfo.InvariantCulture, out _)) return Need(error: $"{variable} needs a date and time.");
        if (request.Trial)
        {
            if (oracle && statements.Any(statement => statement.CommitsOnOracle)) return Need(error: "Oracle commits this statement by itself, so it cannot be rolled back.");
            if (statements.Any(statement => statement.Commits)) return Need(error: "A COMMIT or ROLLBACK cannot be rolled back.");
        }
        if (!request.Confirmed && !request.Trial && statements.Select(statement => statement.Unfiltered()).OfType<string>().ToArray() is { Length: > 0 } unfiltered)
            return Need(unfiltered: unfiltered);

        object? Value(BindVariable variable)
        {
            if (!samples.TryGetValue(variable.ToString(), out var text)) return current.Bind(variable, dialect);
            return variable.Kind switch {
                _ when text is null => null,
                BindVariableKind.UserGroups => text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
                BindVariableKind.Now => dialect.Now(DateTime.Parse(text, CultureInfo.InvariantCulture)),
                BindVariableKind.NowUtc => dialect.NowUtc(DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).UtcDateTime),
                _ => text,
            };
        }

        var outcomes = new List<SqlOutcome>();
        var cancel = runs.Start(request.Id, ct);
        try
        {
            await using var connection = connections.CreateConnection(request.Connection);
            try { await connection.OpenAsync(cancel.Token); }
            catch (Exception error) when (!cancel.IsCancellationRequested) { return Need(error: Describe(error, request.Connection)); }
            var manual = statements.Any(statement => statement.OpensTransaction);
            var transaction = request.Trial ? await connection.BeginTransactionAsync(cancel.Token) : null;
            string? left = null;
            try
            {
                for (var i = 0; i < statements.Count; i++)
                {
                    var outcome = await ExecuteAsync(connection, transaction, statements[i], templates[i], dialect, Value, request, manual, cancel.Token);
                    outcomes.Add(outcome);
                    if (outcome.Error is not null) break;
                }
            }
            finally
            {
                if (transaction is not null)
                {
                    // SQL Server has already rolled back after some errors, and says so by refusing.
                    try { await transaction.RollbackAsync(CancellationToken.None); }
                    catch (Exception error) when (error is DbException or InvalidOperationException) { }
                    await transaction.DisposeAsync();
                }
                // A connection goes back to its pool as it is on these two. The others reset it.
                if (statements.Any(statement => statement.ChangesSession) && kind is not (DatabaseDialect.SqlServer or DatabaseDialect.Postgres))
                    connection.GetType().GetMethod("ClearPool", [connection.GetType()])?.Invoke(null, [connection]);
                if (transaction is null && manual && !oracle && await LeftOpenAsync(connection, kind)) left = "The transaction was still open, so it was rolled back.";
            }
            return new(shown, outcomes, RolledBack: request.Trial || left is not null, Error: left);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested && !ct.IsCancellationRequested)
        { return new(shown, outcomes, Cancelled: true, RolledBack: request.Trial); }
        finally { runs.End(request.Id); }
    }

    /// <summary>The rules publishing holds a row source to, as far as the text alone can break them.</summary>
    public static List<string> RowSourceErrors(string sql, DatabaseDialect kind)
    {
        var errors = new List<string>();
        var dialect = SqlDialect.For(kind)!;
        if (sql.Length > DataSourceDefinition.MaxSourceLength) errors.Add($"A data source takes at most {DataSourceDefinition.MaxSourceLength:N0} characters.");
        else if (SqlTemplate.ParseFor(sql, SqlUse.RowSource, "The query", errors, dialect) is { } query) dialect.CheckRowSource(query, errors);
        return errors;
    }

    private static SqlRunResult Refuse(string error) => new([], [], Error: error);

    private static SqlTemplate? Parse(SqlStatement statement, SqlDialect dialect, List<string> errors)
    {
        // Only a row source may use :REPORT. values, and only the engine's widest use takes :FIELD. and :ARG. values.
        var use = statement.Text.Contains(":REPORT.", StringComparison.OrdinalIgnoreCase) ? SqlUse.RowSource : SqlUse.Handler;
        var text = use == SqlUse.RowSource ? statement.Text.TrimEnd(';') : statement.Text;
        return SqlTemplate.ParseFor(text, use, "The statement", errors, dialect);
    }

    private static SqlVariable Show(BindVariable variable, BindVariableValues current) => variable.Kind switch {
        BindVariableKind.Now => new(variable.ToString(), current.Now.DateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), true),
        BindVariableKind.NowUtc => new(variable.ToString(), current.Now.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), true),
        BindVariableKind.UserGroups => new(variable.ToString(), string.Join(", ", current.User.Groups), true),
        BindVariableKind.UserSid or BindVariableKind.UserName or BindVariableKind.UserKey or BindVariableKind.UserEmail
            => new(variable.ToString(), (string?)current.Value(variable), true),
        _ => new(variable.ToString(), null, false),
    };

    private async Task<SqlOutcome> ExecuteAsync(DbConnection connection, DbTransaction? transaction, SqlStatement statement, SqlTemplate? template, SqlDialect dialect,
        Func<BindVariable, object?> value, SqlRunRequest request, bool manual, CancellationToken cancel)
    {
        var kind = dialect.Kind;
        var line = request.Sql.AsSpan(0, statement.Start).Count('\n') + 1;
        var results = new List<SqlRows>();
        long? affected = null;
        string? sent = null;
        var skipped = 0;
        var clock = Stopwatch.StartNew();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(request.Seconds));
        DbTransaction? cursor = null;
        try
        {
            var parameters = new SqlParameters(dialect, request.Seconds);
            var text = template?.Render(parameters, value) ?? statement.Text;
            if (!statement.Block && kind != DatabaseDialect.SqlServer) text = text.TrimEnd().TrimEnd(';');
            // PostgreSQL sends every row of a query and has no way to stop but cancelling it, which undoes what the query's functions
            // wrote. A cursor reads only the rows to show.
            var paged = kind == DatabaseDialect.Postgres && statement.OnlyReads && !manual;
            if (paged)
            {
                if (transaction is null) transaction = cursor = await connection.BeginTransactionAsync(limit.Token);
                skipped = Cursor.Length;
                text = Cursor + text;
            }
            sent = text;
            await using (var command = parameters.Command(connection, transaction, text))
            {
                if (kind == DatabaseDialect.Postgres) { BindUntyped(command, parameters); ReadAsText(command); }
                await using var stop = new Stopper(connection, command, limit.Token);
                if (paged) await command.ExecuteNonQueryAsync(limit.Token);
                else affected = await ReadAsync(command, results, request.Rows, statement.OnlyReads, limit.Token);
            }
            if (paged)
            {
                skipped = 0;
                await using (var fetch = connection.CreateCommand())
                {
                    fetch.Transaction = transaction;
                    fetch.CommandTimeout = request.Seconds;
                    ReadAsText(fetch);
                    fetch.CommandText = FormattableString.Invariant($"FETCH FORWARD {request.Rows + 1} FROM appblocks_rows");
                    await ReadAsync(fetch, results, request.Rows, false, limit.Token);
                    fetch.CommandText = "CLOSE appblocks_rows";
                    await fetch.ExecuteNonQueryAsync(limit.Token);
                }
                if (cursor is not null) await cursor.CommitAsync(limit.Token);
            }
            if (!statement.Writes || affected < 0) affected = null;
            var (problem, at) = kind is DatabaseDialect.Oracle or DatabaseDialect.Oracle11g && statement is { Defines: true, Block: true }
                ? await CompileErrorsAsync(connection, statement, request.Seconds, limit.Token) : default;
            return Outcome(problem, at);
        }
        catch (Exception) when (cancel.IsCancellationRequested) { throw new OperationCanceledException(cancel); }
        catch (Exception) when (limit.IsCancellationRequested) { return Outcome(request.Seconds == 1 ? "Stopped after 1 second." : $"Stopped after {request.Seconds} seconds.", null); }
        catch (Exception error) { return Outcome(Describe(error, request.Connection), ErrorLine(error, sent, skipped)); }
        finally { if (cursor is not null) await cursor.DisposeAsync(); }

        SqlOutcome Outcome(string? error, int? at) => new(statement.Text, line, results, affected, clock.ElapsedMilliseconds, error, at + line - 1) { OnlyReads = statement.OnlyReads };
    }

    /// <summary>Reads up to <paramref name="limit"/> rows of every result, and runs the command to its end unless it <paramref name="onlyReads"/>.</summary>
    private static async Task<long?> ReadAsync(DbCommand command, List<SqlRows> results, int limit, bool onlyReads, CancellationToken ct)
    {
        await using var reader = await command.ExecuteReaderAsync(ct);
        do
        {
            if (reader.FieldCount == 0) continue;
            var columns = Enumerable.Range(0, reader.FieldCount).Select(i => Column(reader, i)).ToArray();
            var rows = new List<string?[]>();
            var more = false;
            while (await reader.ReadAsync(ct))
            {
                if (rows.Count == limit) { more = true; break; }
                var row = new string?[columns.Length];
                for (var i = 0; i < row.Length; i++) row[i] = Text(reader, i, columns[i].Type);
                rows.Add(row);
            }
            results.Add(new(columns, rows, more));
            if (!more || !onlyReads) continue;
            // Closing the reader would otherwise read the rest of the rows.
            command.Cancel();
            return null;
        } while (await reader.NextResultAsync(ct));
        return reader.RecordsAffected;
    }

    /// <summary>Ends a command when the token does, for the two providers whose own cancellation does not.</summary>
    private sealed class Stopper : IAsyncDisposable
    {
        private readonly CancellationTokenRegistration registration;
        private Timer? timer;

        public Stopper(DbConnection connection, DbCommand command, CancellationToken ct)
        {
            // An interrupt ends only what SQLite is running at that moment, so it is repeated until the command has ended.
            if (connection is SqliteConnection sqlite) registration = ct.Register(() => timer = new(_ => SQLitePCL.raw.sqlite3_interrupt(sqlite.Handle), null, 0, 50));
            else if (connection.GetType().Namespace?.StartsWith("Oracle", StringComparison.Ordinal) == true) registration = ct.Register(command.Cancel);
        }

        public async ValueTask DisposeAsync()
        {
            await registration.DisposeAsync();
            if (timer is not null) await timer.DisposeAsync();
        }
    }

    /// <summary>
    /// Sends a sample without a type, as the engine sends <c>:PARAM.</c> values, so that PostgreSQL reads it as what the SQL compares it
    /// with. A value the engine typed, as for a test for null, keeps its type.
    /// </summary>
    private static void BindUntyped(DbCommand command, SqlParameters parameters)
    {
        for (var i = 0; i < parameters.Bindings.Count; i++)
        {
            if (parameters.Bindings[i].Value is not string) continue;
            var type = command.Parameters[i].GetType().GetProperty("NpgsqlDbType");
            if (type is { CanWrite: true, PropertyType.IsEnum: true } && Enum.TryParse(type.PropertyType, "Unknown", out var unknown)) type.SetValue(command.Parameters[i], unknown);
        }
    }

    /// <summary>
    /// Has PostgreSQL write the values, as psql shows them. Npgsql has no .NET value for some of them, such as an array holding NULL, an
    /// interval in months, a composite or a long number.
    /// </summary>
    private static void ReadAsText(DbCommand command) => command.GetType().GetProperty("AllResultTypesAreUnknown")?.SetValue(command, true);

    /// <summary>Rolls back a transaction the statements opened and never ended, and says whether there was one.</summary>
    private static async Task<bool> LeftOpenAsync(DbConnection connection, DatabaseDialect kind)
    {
        async Task<object?> Ask(string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            return await command.ExecuteScalarAsync(CancellationToken.None);
        }
        try
        {
            if (kind == DatabaseDialect.SqlServer) return Convert.ToInt32(await Ask("DECLARE @open int = @@TRANCOUNT; IF @open > 0 ROLLBACK; SELECT @open"), CultureInfo.InvariantCulture) > 0;
            var open = true;
            if (kind == DatabaseDialect.Postgres)
            {
                // Only a transaction that wrote something has an id. A failed one answers with an error until it is rolled back.
                try { open = await Ask("SELECT txid_current_if_assigned()") is not (null or DBNull); }
                catch (DbException) { }
            }
            await Ask("ROLLBACK");
            return open;
        }
        // SQLite answers ROLLBACK with an error when no transaction is open. A broken connection has none either.
        catch (Exception error) when (error is DbException or InvalidOperationException) { return false; }
    }

    /// <summary>Oracle creates a procedure that does not compile and reports success, so what the compiler said is read from its catalog.</summary>
    private static async Task<(string? Error, int? Line)> CompileErrorsAsync(DbConnection connection, SqlStatement statement, int seconds, CancellationToken ct)
    {
        var tokens = statement.Tokens;
        var i = 0;
        while (i < tokens.Count && !tokens[i].IsAny("PROCEDURE", "FUNCTION", "PACKAGE", "TRIGGER", "TYPE")) i++;
        if (i == tokens.Count) return default;
        var type = tokens[i++].Text.ToUpperInvariant();
        if (i < tokens.Count && tokens[i].Is("BODY")) { type += " BODY"; i++; }
        if (i < tokens.Count && tokens[i].Is("IF")) i += 3; // IF NOT EXISTS
        static string Name(SqlToken token) => token.Quoted ? token.Text.Trim('"') : token.Text.ToUpperInvariant();
        if (i >= tokens.Count) return default;
        var (owner, name) = i + 2 < tokens.Count && tokens[i + 1].Is(".") ? (Name(tokens[i]), Name(tokens[i + 2])) : (null, Name(tokens[i]));
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandTimeout = seconds;
            command.CommandText = "SELECT LINE, TEXT FROM ALL_ERRORS WHERE ATTRIBUTE = 'ERROR' AND NAME = :name AND TYPE = :type AND OWNER = COALESCE(:owner, SYS_CONTEXT('USERENV', 'CURRENT_SCHEMA')) ORDER BY SEQUENCE";
            OracleDialect.Instance.ConfigureCommand(command);
            foreach (var (key, value) in new[] { ("name", name), ("type", type), ("owner", owner) })
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = key;
                parameter.Value = (object?)value ?? DBNull.Value;
                command.Parameters.Add(parameter);
            }
            var errors = new List<string>();
            int? line = null;
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                line ??= Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture);
                errors.Add(reader.GetString(1).Trim());
            }
            return errors.Count == 0 ? default : (string.Join("\n", errors), Math.Max(line!.Value, 1));
        }
        catch (DbException) { return default; }
    }

    /// <summary>A database's message, without what its connection string holds.</summary>
    public string Describe(Exception error, string connection)
    {
        error = error is AggregateException { InnerException: { } inner } ? inner : error;
        // Npgsql's message carries the position as text and a note about hidden detail; its parts do not.
        if (Property(error, "MessageText") is string message)
            error = new InvalidOperationException(string.Join("\n", new[] { message, Property(error, "Detail") as string, Property(error, "Hint") as string }.Where(part => !string.IsNullOrWhiteSpace(part))));
        string? settings = null;
        try { settings = catalog.ForCompilation(connection)?.ConnectionString; }
        catch (Exception lookup) when (lookup is not OperationCanceledException) { }
        return DatabaseProviderError.Describe(error, settings);
    }

    /// <summary>The line of the sent text an error names, from 1; null when the provider does not say, or names a line inside a stored routine.</summary>
    private static int? ErrorLine(Exception error, string? sent, int skipped)
    {
        if (sent is not null && Property(error, "Position") is int position and > 0)
            return sent.AsSpan(0, Math.Clamp(position - 1, skipped, sent.Length)).Count('\n') + 1;
        if (Property(error, "LineNumber") is int line and > 0) return Property(error, "Procedure") is string { Length: > 0 } ? null : line;
        return OracleLine().Match(error.Message) is { Success: true } match ? int.Parse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture) : null;
    }

    [GeneratedRegex(@"ORA-06550: \D*(\d+)")]
    private static partial Regex OracleLine();

    private static object? Property(Exception error, string name) => error is DbException ? error.GetType().GetProperty(name)?.GetValue(error) : null;

    private static SqlColumn Column(DbDataReader reader, int i)
    {
        var number = false;
        var type = "";
        // A provider may not know a column's type, such as a composite type or an assembly's.
        try { type = reader.GetDataTypeName(i); } catch (Exception error) when (error is not OperationCanceledException) { }
        try { number = Type.GetTypeCode(reader.GetFieldType(i)) is >= TypeCode.SByte and <= TypeCode.Decimal; }
        catch (Exception error) when (error is not OperationCanceledException) { }
        return new(reader.GetName(i), type, number || type.Split('(')[0] is "smallint" or "integer" or "bigint" or "numeric" or "real" or "double precision" or "money");
    }

    private static string? Text(DbDataReader reader, int i, string type)
    {
        object value;
        try
        {
            if (reader.IsDBNull(i)) return null;
            value = reader.GetValue(i);
        }
        // A number too large for .NET, or a type it does not know, still has the provider's own form.
        catch (Exception error) when (error is not (OperationCanceledException or DbException))
        {
            try { value = reader.GetProviderSpecificValue(i); }
            catch (Exception second) when (second is not (OperationCanceledException or DbException)) { return $"({type})"; }
        }
        var text = Show(value, type);
        return text.Length > MaxText ? text[..MaxText] + "…" : text;
    }

    private static string Show(object value, string type) => value switch {
        string text => type == "boolean" && text is "t" or "f" ? text == "t" ? "true" : "false" : text,
        bool flag => flag ? "true" : "false",
        byte[] bytes => "0x" + Convert.ToHexString(bytes.AsSpan(0, Math.Min(bytes.Length, MaxBytes))) + (bytes.Length > MaxBytes ? $"… ({bytes.Length} bytes)" : ""),
        DateTime date when type.Equals("date", StringComparison.OrdinalIgnoreCase) && date.TimeOfDay == TimeSpan.Zero => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateTime date => date.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture) + (date.Kind == DateTimeKind.Utc ? "Z" : ""),
        DateTimeOffset date => date.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture),
        DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly time => time.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };
}
