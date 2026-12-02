using System.Data.Common;
using System.Globalization;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.Databases;
using AurorisNet.AppBlocks.DataSources;

namespace AurorisNet.AppBlocks.Setup;

/// <summary>Converts application references from Umbraco's old member IDs to the same members' permanent keys.</summary>
public static class MemberAccountKeyConversion
{
    /// <summary>Identify the open database so a transition can exclude the CMS database across connection aliases.</summary>
    public static async Task<string> DatabaseIdentityAsync(DbConnection connection, CancellationToken ct)
    {
        if (connection is Microsoft.Data.Sqlite.SqliteConnection) return "sqlite/" + Path.GetFullPath(connection.DataSource);
        if (connection is not Microsoft.Data.SqlClient.SqlConnection) throw new NotSupportedException("The transition requires SQLite or SQL Server.");
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT CONCAT('sqlserver/',CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')),'/',DB_NAME())";
        return (string)(await command.ExecuteScalarAsync(ct))!;
    }

    /// <summary>
    /// Call with the ID-to-key index from the original install and the application's SQLite or SQL Server transition transaction.
    /// Only decimal member IDs in the declared text columns are converted. Validate every reference before
    /// writing so an unmapped member can be reported while the original accounts are still available.
    /// The caller commits the conversion and its completion record together.
    /// </summary>
    public static async Task ConvertAsync(DbConnection connection, DbTransaction transaction,
        IReadOnlyDictionary<int, Guid> memberKeys, IReadOnlyList<(string Table, string Column)> columns,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(memberKeys);
        ArgumentNullException.ThrowIfNull(columns);
        if (transaction.Connection != connection)
            throw new ArgumentException("The transition transaction must belong to the open application connection.", nameof(transaction));
        if (memberKeys.Values.Contains(Guid.Empty) || memberKeys.Values.Distinct().Count() != memberKeys.Count)
            throw new ArgumentException("Each original member must have its own non-empty GUID.", nameof(memberKeys));

        var kind = DatabaseKinds.Of(connection);
        if (kind is not (DatabaseDialect.Sqlite or DatabaseDialect.SqlServer))
            throw new NotSupportedException($"Member key conversion is not implemented for {kind}.");
        var dialect = SqlDialect.For(kind)!;
        var changes = new List<(string Table, string Column, string OldId, Guid Key)>();
        foreach (var (table, column) in columns)
        {
            var name = TableName.Parse(table) ?? throw new ArgumentException($"Invalid table name '{table}'.", nameof(columns));
            if (!SqlTemplate.IsIdentifier(column))
                throw new ArgumentException($"Invalid account-key column name '{column}'.", nameof(columns));
            var quotedTable = dialect.Quote(name);
            var quotedColumn = dialect.Quote(column);
            // A database collation can equate '101' with '101 ' or full-width digits. Keep these
            // values distinct during inspection and only update the exact value we validated.
            var source = $"src.{quotedColumn}";
            using var select = ApplicationDatabase.CreateCommand(connection, transaction,
                $"SELECT DISTINCT {source}, {ExactText(source)} FROM {quotedTable} src WHERE {source} IS NOT NULL");
            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var value = reader.GetString(0);
                if (value.Length == 0 || !value.All(char.IsAsciiDigit)) continue;
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || !memberKeys.TryGetValue(id, out var key))
                    throw new InvalidOperationException($"Member ID '{value}' in {table}.{column} has no matching member in the original installation.");
                changes.Add((quotedTable, quotedColumn, value, key));
            }
        }

        foreach (var (table, column, oldId, key) in changes)
        {
            using var update = ApplicationDatabase.CreateCommand(connection, transaction,
                $"UPDATE {table} SET {column} = @memberKey WHERE {column} = @oldId AND {ExactText(column)} = {ExactText("@oldId")}",
                ("memberKey", key.ToString("D")), ("oldId", oldId));
            await update.ExecuteNonQueryAsync(cancellationToken);
        }

        string ExactText(string operand) => kind == DatabaseDialect.SqlServer
            ? $"CONVERT(varbinary(max), CONVERT(nvarchar(max), {operand}))"
            : $"{operand} COLLATE BINARY";
    }
}
