using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.DataSources;

namespace AurorisNet.AppBlocks.Procedures;

internal sealed record DatabaseRoutine(string Schema, string Name, string Kind, string? Identity,
    string Source, string Hash, IReadOnlyList<ProcedureParameter> Parameters, IReadOnlyList<ProcedureColumn> Columns,
    string ObjectId, bool Valid);

internal static class DatabaseProcedureCatalog
{
    internal static string Hash(string text) => Convert.ToHexStringLower(
        SHA256.HashData(Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n").Replace('\r', '\n'))));

    internal static DbCommand Command(DbConnection connection, DbTransaction? transaction, string sql, int timeout)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = timeout;
        command.CommandText = sql;
        if (DatabaseKinds.Of(connection) == DatabaseDialect.Oracle) SqlDialect.For(DatabaseDialect.Oracle)!.ConfigureCommand(command);
        return command;
    }

    internal static void Bind(DbCommand command, string name, object? value)
    {
        var p = command.CreateParameter();
        p.ParameterName = name;
        p.Value = value ?? DBNull.Value;
        command.Parameters.Add(p);
    }

    internal static async Task<string> DefaultSchema(DbConnection c, DatabaseDialect d, int timeout, CancellationToken ct)
    {
        using var cmd = Command(c, null, d switch {
            DatabaseDialect.SqlServer => "SELECT SCHEMA_NAME()",
            DatabaseDialect.Postgres => "SELECT current_schema()",
            _ => "SELECT SYS_CONTEXT('USERENV', 'CURRENT_SCHEMA') FROM DUAL"
        }, timeout);
        return (string?)await cmd.ExecuteScalarAsync(ct) ?? throw new InvalidOperationException("The connection has no default schema.");
    }

    internal static async Task<IReadOnlyList<DatabaseRoutine>> Read(DbConnection c, DbTransaction? tx, DatabaseDialect d,
        string? schema, string? name, int timeout, CancellationToken ct, bool skipUnreadable = false, bool includeInvalidOracle = false)
    {
        var rows = new List<(string Schema, string Name, string Kind, string? Identity, string? Source, bool Valid, string ObjectId)>();
        var sql = d switch {
            DatabaseDialect.SqlServer => """
                SELECT s.name, o.name, CASE WHEN o.type = 'P' THEN 'PROCEDURE' ELSE 'FUNCTION' END,
                    CAST(NULL AS nvarchar(4000)), OBJECT_DEFINITION(o.object_id), CAST(1 AS bit), CONVERT(varchar(20), o.object_id)
                FROM sys.objects o JOIN sys.schemas s ON s.schema_id = o.schema_id
                WHERE o.type IN ('P','IF','TF') AND o.is_ms_shipped = 0
                """,
            DatabaseDialect.Postgres => """
                SELECT n.nspname, p.proname, CASE WHEN p.prokind = 'p' THEN 'PROCEDURE' ELSE 'FUNCTION' END,
                    pg_get_function_identity_arguments(p.oid), pg_get_functiondef(p.oid), (p.prokind = 'p' OR p.proretset), p.oid::text
                FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
                WHERE p.prokind IN ('p','f')
                  AND n.nspname NOT IN ('pg_catalog','information_schema') AND n.nspname NOT LIKE 'pg_toast%'
                """,
            _ => """
                SELECT owner, object_name, object_type, NULL, NULL, CASE WHEN status = 'VALID' THEN 1 ELSE 0 END, TO_CHAR(object_id)
                FROM all_objects WHERE object_type IN ('PROCEDURE','FUNCTION') AND subobject_name IS NULL
                """
        };
        // Exact catalog spelling is used for managed objects. Unqualified discovery lists all visible routines.
        var schemaCol = d switch { DatabaseDialect.SqlServer => "s.name", DatabaseDialect.Postgres => "n.nspname", _ => "owner" };
        var nameCol = d switch { DatabaseDialect.SqlServer => "o.name", DatabaseDialect.Postgres => "p.proname", _ => "object_name" };
        var mark = d is DatabaseDialect.Oracle or DatabaseDialect.Oracle11g ? ":" : "@";
        if (d == DatabaseDialect.Postgres && name is null) sql += " AND (p.prokind = 'p' OR p.proretset)";
        if (schema is not null) sql += $" AND {schemaCol} = {mark}schema";
        if (name is not null) sql += $" AND {nameCol} = {mark}name";
        using (var cmd = Command(c, tx, sql, timeout))
        {
            if (schema is not null) Bind(cmd, "schema", schema);
            if (name is not null) Bind(cmd, "name", name);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                rows.Add((r.GetString(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3),
                    r.IsDBNull(4) ? null : r.GetString(4), Convert.ToBoolean(r.GetValue(5)), r.GetString(6)));
        }
        var result = new List<DatabaseRoutine>();
        var oracle = d is DatabaseDialect.Oracle or DatabaseDialect.Oracle11g;
        foreach (var row in rows)
        {
            if (skipUnreadable && (!row.Valid || !oracle && string.IsNullOrWhiteSpace(row.Source))) continue;
            if (!row.Valid && !(oracle && includeInvalidOracle))
                throw new InvalidOperationException($"Routine {row.Schema}.{row.Name} is invalid or unsupported.");
            var source = row.Source;
            if (oracle)
            {
                using var cmd = Command(c, tx, """
                    SELECT text FROM all_source WHERE owner = :owner AND name = :name AND type = :kind ORDER BY line
                    """, timeout);
                Bind(cmd, "owner", row.Schema); Bind(cmd, "name", row.Name); Bind(cmd, "kind", row.Kind);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                var body = new StringBuilder();
                while (await r.ReadAsync(ct)) if (!r.IsDBNull(0)) body.Append(r.GetString(0));
                if (body.Length > 0) source = "CREATE OR REPLACE " + body;
            }
            if (string.IsNullOrWhiteSpace(source)) throw new InvalidOperationException($"The definition of {row.Schema}.{row.Name} is not readable.");
            var hash = Hash(source);
            if (!row.Valid)
            {
                result.Add(new(row.Schema, row.Name, row.Kind, row.Identity, source, hash, [], [], row.ObjectId, false));
                continue;
            }
            // SQL Server stores the last ALTER statement verbatim. Import must yield a
            // deployable CREATE statement while the fingerprint describes the catalog.
            if (d == DatabaseDialect.SqlServer && source.TrimStart().StartsWith("ALTER ", StringComparison.OrdinalIgnoreCase))
                source = System.Text.RegularExpressions.Regex.Replace(source, @"^(\s*)ALTER\s+", "$1CREATE OR ALTER ", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            IReadOnlyList<ProcedureParameter> parameters;
            var columns = new List<ProcedureColumn>();
            try { parameters = await ReadParameters(c, tx, d, row.Schema, row.Name, row.Kind, source, columns, timeout, ct); }
            catch (InvalidOperationException) when (skipUnreadable) { continue; }
            if (d == DatabaseDialect.SqlServer && !skipUnreadable)
                await DescribeSqlServerAsync(c, tx, row.Schema, row.Name, row.Kind, columns, timeout, ct);
            result.Add(new(row.Schema, row.Name, row.Kind, row.Identity, source, hash, parameters, columns, row.ObjectId, true));
        }
        return result;
    }

    // Read metadata only. Dynamic SQL and temporary tables may have no statically known result.
    private static async Task DescribeSqlServerAsync(DbConnection c, DbTransaction? tx, string schema, string name, string kind,
        List<ProcedureColumn> columns, int timeout, CancellationToken ct)
    {
        using var cmd = Command(c, tx, kind == "FUNCTION" ? """
            SELECT name, COALESCE(TYPE_NAME(system_type_id), TYPE_NAME(user_type_id)) FROM sys.columns
            WHERE object_id = OBJECT_ID(QUOTENAME(@schema) + '.' + QUOTENAME(@name)) ORDER BY column_id
            """ : """
            SELECT name, system_type_name FROM sys.dm_exec_describe_first_result_set_for_object(
                OBJECT_ID(QUOTENAME(@schema) + '.' + QUOTENAME(@name)), 0)
            WHERE error_number IS NULL AND is_hidden = 0 ORDER BY column_ordinal
            """, timeout);
        Bind(cmd, "schema", schema);
        Bind(cmd, "name", name);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            if (reader.IsDBNull(0) || reader.IsDBNull(1))
            {
                columns.Clear();
                break;
            }
            columns.Add(new(reader.GetString(0), reader.GetString(1).Split('(')[0]));
        }
    }

    private static ProcedureParameter Parameter(string name, string type, ProcedureDirection direction, bool hasDefault, int ordinal)
        => new(name, direction == ProcedureDirection.Out ? ParameterSource.Output : ParameterSource.DataSource,
            type, direction, direction != ProcedureDirection.Out && !hasDefault, hasDefault) {
                StoreType = type, Ordinal = ordinal, IsCursor = type.Equals("REF CURSOR", StringComparison.OrdinalIgnoreCase)
                    || type.Equals("SYS_REFCURSOR", StringComparison.OrdinalIgnoreCase)
            };

    private static async Task<IReadOnlyList<ProcedureParameter>> ReadParameters(DbConnection c, DbTransaction? tx, DatabaseDialect d,
        string schema, string name, string kind, string source, List<ProcedureColumn> columns, int timeout, CancellationToken ct)
    {
        var parameters = new List<ProcedureParameter>();
        if (d == DatabaseDialect.SqlServer)
        {
            using var cmd = Command(c, tx, """
                SELECT p.name, COALESCE(TYPE_NAME(p.system_type_id), TYPE_NAME(p.user_type_id)), p.max_length, p.precision, p.scale, p.is_output, p.parameter_id
                FROM sys.parameters p JOIN sys.objects o ON o.object_id = p.object_id
                JOIN sys.schemas s ON s.schema_id = o.schema_id
                WHERE s.name = @schema AND o.name = @name AND p.parameter_id > 0 ORDER BY p.parameter_id
                """, timeout);
            Bind(cmd, "schema", schema); Bind(cmd, "name", name);
            var defaults = SqlServerDefaults(source);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var n = r.GetString(0).TrimStart('@');
                var type = r.GetString(1);
                var len = Convert.ToInt32(r.GetValue(2));
                var size = type.ToLowerInvariant() switch {
                    "nvarchar" or "nchar" => len < 0 ? "max" : (len / 2).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "varchar" or "char" or "binary" or "varbinary" => len < 0 ? "max" : len.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "decimal" or "numeric" => $"{r.GetValue(3)},{r.GetValue(4)}",
                    _ => null
                };
                if (size is not null) type += "(" + size + ")";
                parameters.Add(Parameter(n, type, r.GetBoolean(5) ? ProcedureDirection.InOut : ProcedureDirection.In,
                    defaults.Contains(n) || r.GetBoolean(5), Convert.ToInt32(r.GetValue(6))));
            }
        }
        else if (d == DatabaseDialect.Postgres)
        {
            using var cmd = Command(c, tx, """
                SELECT p.proargnames[a.ord::int], COALESCE(p.proargmodes[a.ord::int]::text, 'i'),
                    format_type(a.typ, NULL), p.pronargdefaults
                FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
                CROSS JOIN LATERAL unnest(COALESCE(p.proallargtypes, p.proargtypes::oid[]))
                    WITH ORDINALITY AS a(typ, ord)
                WHERE n.nspname = @schema AND p.proname = @name AND p.prokind IN ('p','f')
                ORDER BY p.oid, a.ord
                """, timeout);
            Bind(cmd, "schema", schema); Bind(cmd, "name", name);
            var raw = new List<(string? Name, string Mode, string Type)>();
            var defaults = 0;
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct))
                {
                    raw.Add((r.IsDBNull(0) ? null : r.GetString(0), r.GetString(1), r.GetString(2)));
                    defaults = Convert.ToInt32(r.GetValue(3));
                }
            var inputs = raw.Count(p => p.Mode is "i" or "b");
            var inputIndex = 0;
            foreach (var p in raw)
            {
                if (p.Mode == "t" && p.Name != null)
                {
                    columns.Add(new(p.Name, p.Type));
                    continue;
                }
                if (string.IsNullOrEmpty(p.Name) || p.Mode is not ("i" or "o" or "b"))
                    throw new InvalidOperationException("Unnamed or variadic routine arguments are not supported.");
                var input = p.Mode is "i" or "b";
                var hasDefault = input && ++inputIndex > inputs - defaults;
                parameters.Add(Parameter(p.Name, p.Type, p.Mode == "o" ? ProcedureDirection.Out :
                    p.Mode == "b" ? ProcedureDirection.InOut : ProcedureDirection.In, hasDefault, parameters.Count + 1));
            }
        }
        else
        {
            using var cmd = Command(c, tx, """
                SELECT argument_name, in_out, data_type, defaulted, position
                FROM all_arguments WHERE owner = :schema AND object_name = :name AND package_name IS NULL
                    AND data_level = 0 AND position > 0 ORDER BY sequence
                """, timeout);
            Bind(cmd, "schema", schema); Bind(cmd, "name", name);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                if (r.IsDBNull(0)) throw new InvalidOperationException("Unnamed routine arguments are not supported.");
                var direction = r.GetString(1) switch { "IN" => ProcedureDirection.In, "OUT" => ProcedureDirection.Out,
                    "IN/OUT" => ProcedureDirection.InOut, _ => throw new InvalidOperationException("Unsupported argument direction.") };
                parameters.Add(Parameter(r.GetString(0), r.IsDBNull(2) ? "" : r.GetString(2), direction,
                    !r.IsDBNull(3) && r.GetString(3) == "Y", Convert.ToInt32(r.GetValue(4))));
            }
        }
        return parameters;
    }

    internal static HashSet<string> SqlServerDefaults(string source)
    {
        var tokens = RoutineSql.Lex(source, DatabaseDialect.SqlServer);
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? current = null;
        var depth = 0;
        foreach (var t in tokens)
        {
            if (t.Quoted) continue;
            if (t.Text.Equals("AS", StringComparison.OrdinalIgnoreCase) || t.Text.Equals("RETURNS", StringComparison.OrdinalIgnoreCase)) break;
            if (t.Text == "(") depth++;
            else if (t.Text == ")") depth--;
            else if (t.Text.StartsWith('@') && depth <= 1) current = t.Text[1..];
            else if (t.Text == "=" && current is not null) found.Add(current);
            else if (t.Text == "," && depth <= 1) current = null;
        }
        return found;
    }
}
