using System.Data.Common;
using AurorisNet.AppBlocks.Attachments;
using AurorisNet.AppBlocks.Authentication;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.Setup;
using InteractiveReport.AspNetCore;
using InteractiveReport.Core.Authorization;
using InteractiveReport.Core.Execution;
using InteractiveReport.Core.SavedReports;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace AurorisNet.AppBlocks.InteractiveReports.Reports;

/// <summary>Apply each store's conversion and completion record in the same application database transaction.</summary>
public sealed class AppBlocksMemberTransition(ConnectionCatalog catalog, IReportConnectionFactory reports,
    ISavedReportStore savedViews, IAdministratorStore administrators, IOptionsMonitor<InteractiveReportOptions> reportSettings,
    IOptions<AttachmentSettings> attachmentSettings)
{
    public async Task ApplyAsync(IReadOnlyDictionary<int, Guid> keys, string cmsDatabase, CancellationToken ct)
    {
        var options = reportSettings.CurrentValue;
        var saved = options.SavedReports;
        if ((string.IsNullOrWhiteSpace(options.IdentityClaim) || options.IdentityClaim == ApplicationAccessPolicy.AccountKeyClaim)
            && (!string.IsNullOrWhiteSpace(saved.Connection) || !string.IsNullOrWhiteSpace(saved.DataSource)))
        {
            var viewStore = savedViews is SavedViewStore wrapper ? wrapper.Inner : savedViews;
            if (viewStore is SqlSavedReportStore store)
                await ConvertReportColumnAsync(store.Configuration.ConnectionName, store.Configuration.TableName, "OWNER");
            if (administrators is SqlAdministratorStore admin)
                await ConvertReportColumnAsync(admin.Configuration.ConnectionName, admin.Configuration.TableName, "IDENTITY_VALUE");
        }

        async Task ConvertReportColumnAsync(string connection, string table, string column)
        {
            await using var db = catalog.List().Any(item => item.Name.Equals(connection, StringComparison.OrdinalIgnoreCase))
                ? catalog.Inspectable(connection) : reports.CreateConnection(connection);
            await MigrateAsync(db, cmsDatabase, table, (tx, token) => MemberAccountKeyConversion.ConvertAsync(db, tx, keys, [(table, column)], token), ct);
        }
        await using var attachments = catalog.Inspectable(attachmentSettings.Value.ConnectionName);
        await MigrateAsync(attachments, cmsDatabase, "APP_ATTACHMENT_LINK", (tx, token) => AttachmentStore.ClearPendingAsync(attachments, tx, token), ct);
    }

    private static async Task MigrateAsync(DbConnection db, string cmsDatabase, string table, Func<DbTransaction, CancellationToken, Task> apply, CancellationToken ct)
    {
        if (db is SqliteConnection sqlite && db.State != System.Data.ConnectionState.Open)
        {
            var original = new SqliteConnectionStringBuilder(sqlite.ConnectionString);
            if (original.Mode != SqliteOpenMode.Memory && !original.DataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
                && !File.Exists(original.DataSource)) return;
            if (original.Mode == SqliteOpenMode.ReadWriteCreate) original.Mode = SqliteOpenMode.ReadWrite;
            sqlite.ConnectionString = original.ToString();
        }
        if (db is not (SqlConnection or SqliteConnection))
            throw new NotSupportedException($"The account-key transition for {table} requires SQLite or SQL Server.");
        if (db.State != System.Data.ConnectionState.Open) await db.OpenAsync(ct);
        if (string.Equals(cmsDatabase, await MemberAccountKeyConversion.DatabaseIdentityAsync(db, ct), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"The application store for {table} points to the CMS database.");
        using var exists = db.CreateCommand();
        exists.CommandText = db is SqlConnection
            ? "SELECT COUNT(*) FROM sys.tables WHERE schema_id=SCHEMA_ID() AND name=@table"
            : "SELECT COUNT(*) FROM sqlite_schema WHERE type='table' AND name=@table COLLATE NOCASE";
        var name = exists.CreateParameter();
        name.ParameterName = "@table";
        name.Value = table;
        exists.Parameters.Add(name);
        if (Convert.ToInt64(await exists.ExecuteScalarAsync(ct)) == 0) return;
        await using var tx = await db.BeginTransactionAsync(ct);
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = db is SqlConnection
            ? "IF OBJECT_ID('APPBLOCKS_ACCOUNT_KEY_TRANSITION','U') IS NULL CREATE TABLE APPBLOCKS_ACCOUNT_KEY_TRANSITION (STORE nvarchar(255) PRIMARY KEY)"
            : "CREATE TABLE IF NOT EXISTS APPBLOCKS_ACCOUNT_KEY_TRANSITION (STORE TEXT PRIMARY KEY)";
        await command.ExecuteNonQueryAsync(ct);
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@store";
        parameter.Value = table;
        command.Parameters.Add(parameter);
        command.CommandText = "SELECT COUNT(*) FROM APPBLOCKS_ACCOUNT_KEY_TRANSITION WHERE STORE = @store";
        if (Convert.ToInt64(await command.ExecuteScalarAsync(ct)) == 0)
        {
            await apply(tx, ct);
            command.CommandText = "INSERT INTO APPBLOCKS_ACCOUNT_KEY_TRANSITION (STORE) VALUES (@store)";
            await command.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }
}
