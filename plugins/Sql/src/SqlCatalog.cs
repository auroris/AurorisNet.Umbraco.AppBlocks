using System.Data.Common;
using System.Globalization;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.DataSources;

namespace AurorisNet.AppBlocks.SqlWorkspace;

/// <param name="Bare">Whether a statement finds it by name alone, without the schema.</param>
/// <param name="Key">The columns of its primary key.</param>
internal sealed record CatalogTable(string? Schema, string Name, bool Bare, IReadOnlyList<string> Key);

/// <summary>A declared foreign key. The columns are in pairs, in the order of the key.</summary>
internal sealed record CatalogLink(string? Schema, string Table, IReadOnlyList<string> Columns, string? ToSchema, string ToTable, IReadOnlyList<string> ToColumns);

/// <param name="Dialect">How the connection's SQL is written: sqlite, sqlserver, postgres or oracle.</param>
internal sealed record Catalog(string Dialect, IReadOnlyList<CatalogTable> Tables, IReadOnlyList<CatalogLink> Links);

internal sealed record CatalogColumn(string Name, string Type);

/// <summary>A table or view as its own database names it.</summary>
internal sealed record CatalogColumns(string? Schema, string Name, IReadOnlyList<CatalogColumn> Columns);

/// <summary>What the builder draws from: the tables and views of a connection, how they refer to each other, and the columns of some of them.</summary>
internal sealed class SqlCatalog(IApplicationConnectionFactory connections)
{
    private const int Seconds = 30;

    public async Task<Catalog> ReadAsync(string name, CancellationToken ct)
    {
        var kind = connections.Dialect(name);
        await using var connection = connections.CreateConnection(name);
        await connection.OpenAsync(ct);
        var (tables, keys, links) = Queries(kind);

        var key = (await RowsAsync(connection, keys, ct)).ToLookup(row => (row[0], row[1]), row => row[2]!);
        var found = (await RowsAsync(connection, tables, ct))
            .Select(row => new CatalogTable(row[0], row[1]!, row[2] == "1", key[(row[0], row[1])].ToArray())).ToArray();

        var declared = new List<CatalogLink>();
        foreach (var constraint in (await RowsAsync(connection, links, ct)).GroupBy(row => (row[0], row[1], row[2])))
        {
            var rows = constraint.ToArray();
            // SQLite takes a foreign key to a table that is not there, or that names no column and has no primary key.
            if (rows.Any(row => row[5] is null || row[6] is null)) continue;
            declared.Add(new(rows[0][0], rows[0][1]!, rows.Select(row => row[3]!).ToArray(), rows[0][4], rows[0][5]!, rows.Select(row => row[6]!).ToArray()));
        }
        return new(kind is DatabaseDialect.Oracle11g ? "oracle" : kind.ToString().ToLowerInvariant(), found, declared);
    }

    /// <summary>The columns of each table, named as a statement names it. Null stands for one the connection does not find.</summary>
    public async Task<IReadOnlyList<CatalogColumns?>> ColumnsAsync(string name, IReadOnlyList<string> tables, CancellationToken ct)
    {
        var dialect = SqlDialect.For(connections.Dialect(name))!;
        await using var connection = connections.CreateConnection(name);
        await connection.OpenAsync(ct);
        return tables.Select(text => {
            ct.ThrowIfCancellationRequested();
            return TableName.Parse(text) is { } table && dialect.ReadTable(connection, table, Seconds) is { } schema
                ? new CatalogColumns(schema.Name.Schema, schema.Name.Name, schema.Columns.Select(column => new CatalogColumn(column.Name, Declared(column))).ToArray())
                : null;
        }).ToArray();
    }

    /// <summary>The type with its size, as a declaration would have it.</summary>
    private static string Declared(TableColumn column)
    {
        if (column.StoreType.Contains('(', StringComparison.Ordinal)) return column.StoreType;
        if (column.Length is { } length) return FormattableString.Invariant($"{column.StoreType}({length})");
        return column.StoreType.ToUpperInvariant() is "DECIMAL" or "NUMERIC" or "NUMBER" && column.Precision is { } precision
            ? FormattableString.Invariant($"{column.StoreType}({precision}{(column.Scale is > 0 and { } scale ? $",{scale}" : "")})") : column.StoreType;
    }

    private static async Task<List<string?[]>> RowsAsync(DbConnection connection, string sql, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = Seconds;
        var rows = new List<string?[]>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var row = new string?[reader.FieldCount];
            for (var i = 0; i < row.Length; i++) row[i] = reader.IsDBNull(i) ? null : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture);
            rows.Add(row);
        }
        return rows;
    }

    /// <summary>
    /// Three queries for the whole connection. Tables: schema, name, and 1 when the name alone finds it. Keys: schema, table, column. Links:
    /// schema, table, constraint, column, then the schema, table and column it refers to. Key columns come in the order of the key.
    /// </summary>
    private static (string Tables, string Keys, string Links) Queries(DatabaseDialect kind) => kind switch {
        DatabaseDialect.Sqlite => (
            "SELECT NULL, name, 1 FROM sqlite_schema WHERE type IN ('table', 'view') AND name NOT LIKE 'sqlite\\_%' ESCAPE '\\' ORDER BY name COLLATE NOCASE",
            """
            SELECT NULL, m.name, c.name FROM sqlite_schema m JOIN pragma_table_info(m.name) c
            WHERE m.type = 'table' AND c.pk > 0 ORDER BY m.name, c.pk
            """,
            // A key that names no columns refers to the primary key.
            """
            SELECT NULL, m.name, f.id, f."from", NULL, t.name, COALESCE(f."to", (SELECT c.name FROM pragma_table_info(t.name) c WHERE c.pk = f.seq + 1))
            FROM sqlite_schema m JOIN pragma_foreign_key_list(m.name) f
            LEFT JOIN sqlite_schema t ON t.type = 'table' AND t.name = f."table" COLLATE NOCASE
            WHERE m.type = 'table' ORDER BY m.name, f.id DESC, f.seq
            """),
        DatabaseDialect.SqlServer => (
            """
            SELECT SCHEMA_NAME(o.schema_id), o.name, CASE WHEN OBJECT_ID(QUOTENAME(o.name)) = o.object_id THEN 1 ELSE 0 END
            FROM sys.objects o WHERE o.type IN ('U', 'V') AND o.is_ms_shipped = 0 ORDER BY 1, 2
            """,
            """
            SELECT SCHEMA_NAME(o.schema_id), o.name, c.name FROM sys.indexes i
            JOIN sys.objects o ON o.object_id = i.object_id AND o.type = 'U' AND o.is_ms_shipped = 0
            JOIN sys.index_columns k ON k.object_id = i.object_id AND k.index_id = i.index_id AND k.is_included_column = 0
            JOIN sys.columns c ON c.object_id = k.object_id AND c.column_id = k.column_id
            WHERE i.is_primary_key = 1 ORDER BY i.object_id, k.key_ordinal
            """,
            """
            SELECT SCHEMA_NAME(o.schema_id), o.name, f.name, c.name, SCHEMA_NAME(t.schema_id), t.name, tc.name FROM sys.foreign_keys f
            JOIN sys.foreign_key_columns k ON k.constraint_object_id = f.object_id
            JOIN sys.objects o ON o.object_id = k.parent_object_id
            JOIN sys.columns c ON c.object_id = k.parent_object_id AND c.column_id = k.parent_column_id
            JOIN sys.objects t ON t.object_id = k.referenced_object_id
            JOIN sys.columns tc ON tc.object_id = k.referenced_object_id AND tc.column_id = k.referenced_column_id
            ORDER BY o.name, f.name, k.constraint_column_id
            """),
        DatabaseDialect.Postgres => (
            """
            SELECT n.nspname, c.relname, CASE WHEN pg_catalog.pg_table_is_visible(c.oid) THEN 1 ELSE 0 END
            FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind IN ('r', 'p', 'v', 'm', 'f') AND n.nspname <> 'information_schema' AND n.nspname NOT LIKE 'pg\_%'
              AND pg_catalog.has_schema_privilege(n.oid, 'USAGE') ORDER BY 1, 2
            """,
            """
            SELECT n.nspname, c.relname, a.attname FROM pg_catalog.pg_constraint k
            CROSS JOIN LATERAL unnest(k.conkey) WITH ORDINALITY x(attnum, position)
            JOIN pg_catalog.pg_class c ON c.oid = k.conrelid JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
            JOIN pg_catalog.pg_attribute a ON a.attrelid = c.oid AND a.attnum = x.attnum
            WHERE k.contype = 'p' ORDER BY k.oid, x.position
            """,
            // A partition repeats its parent's keys, so only the ones declared on the table itself count.
            """
            SELECT n.nspname, c.relname, CAST(k.oid AS text), a.attname, tn.nspname, t.relname, ta.attname FROM pg_catalog.pg_constraint k
            CROSS JOIN LATERAL unnest(k.conkey, k.confkey) WITH ORDINALITY x(attnum, toattnum, position)
            JOIN pg_catalog.pg_class c ON c.oid = k.conrelid JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
            JOIN pg_catalog.pg_class t ON t.oid = k.confrelid JOIN pg_catalog.pg_namespace tn ON tn.oid = t.relnamespace
            JOIN pg_catalog.pg_attribute a ON a.attrelid = c.oid AND a.attnum = x.attnum
            JOIN pg_catalog.pg_attribute ta ON ta.attrelid = t.oid AND ta.attnum = x.toattnum
            WHERE k.contype = 'f' AND k.conparentid = 0 ORDER BY c.relname, k.conname, k.oid, x.position
            """),
        _ => (
            """
            SELECT OWNER, OBJECT_NAME, 1 FROM ALL_OBJECTS WHERE OWNER = SYS_CONTEXT('USERENV', 'CURRENT_SCHEMA')
              AND OBJECT_TYPE IN ('TABLE', 'VIEW', 'MATERIALIZED VIEW') AND OBJECT_NAME NOT LIKE 'BIN$%'
            GROUP BY OWNER, OBJECT_NAME ORDER BY OBJECT_NAME
            """,
            """
            SELECT c.OWNER, c.TABLE_NAME, k.COLUMN_NAME FROM ALL_CONSTRAINTS c
            JOIN ALL_CONS_COLUMNS k ON k.OWNER = c.OWNER AND k.CONSTRAINT_NAME = c.CONSTRAINT_NAME
            WHERE c.OWNER = SYS_CONTEXT('USERENV', 'CURRENT_SCHEMA') AND c.CONSTRAINT_TYPE = 'P' ORDER BY c.TABLE_NAME, k.POSITION
            """,
            """
            SELECT c.OWNER, c.TABLE_NAME, c.CONSTRAINT_NAME, k.COLUMN_NAME, t.OWNER, t.TABLE_NAME, t.COLUMN_NAME FROM ALL_CONSTRAINTS c
            JOIN ALL_CONS_COLUMNS k ON k.OWNER = c.OWNER AND k.CONSTRAINT_NAME = c.CONSTRAINT_NAME
            JOIN ALL_CONS_COLUMNS t ON t.OWNER = c.R_OWNER AND t.CONSTRAINT_NAME = c.R_CONSTRAINT_NAME AND t.POSITION = k.POSITION
            WHERE c.OWNER = SYS_CONTEXT('USERENV', 'CURRENT_SCHEMA') AND c.CONSTRAINT_TYPE = 'R' ORDER BY c.TABLE_NAME, c.CONSTRAINT_NAME, k.POSITION
            """),
    };
}
