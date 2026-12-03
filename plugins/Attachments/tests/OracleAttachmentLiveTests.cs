using Oracle.ManagedDataAccess.Client;

namespace AurorisNet.AppBlocks.Tests;

public sealed class OracleAttachmentLiveTests
{
    [Fact(Explicit = true)]
    public async Task Attachments_support_uploads_renames_owner_isolation_removal_and_purge()
    {
        var supplied = Environment.GetEnvironmentVariable("APPBLOCKS_ORACLE_ATTACHMENTS_CONNECTION");
        Assert.False(string.IsNullOrWhiteSpace(supplied), "Set APPBLOCKS_ORACLE_ATTACHMENTS_CONNECTION to a disposable Oracle 12c or newer schema with a tablespace quota and CREATE TABLE.");
        var connectionString = new OracleConnectionStringBuilder(supplied) { Pooling = false, ConnectionTimeout = 10 }.ConnectionString;
        await using var database = new OracleConnection(connectionString);
        await database.OpenAsync(TestContext.Current.CancellationToken);
        Assert.True(int.Parse(database.ServerVersion.Split('.')[0]) >= 12, "The attachment schema requires Oracle 12c or later.");

        await using var check = database.CreateCommand();
        check.CommandText = """
            SELECT OBJECT_NAME FROM ALL_OBJECTS
            WHERE OWNER = SYS_CONTEXT('USERENV', 'CURRENT_SCHEMA')
              AND OBJECT_NAME IN ('APP_ATTACHMENT_LINK', 'APP_ATTACHMENT', 'APP_SCHEMA', 'IX_APP_ATTACHMENT_LINK_OWNER')
            """;
        var existing = await check.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        Assert.True(existing is null, $"{existing} already exists. Supply an empty test schema.");

        try { await AttachmentStoreTests.Exercise(connectionString, text => new OracleConnection(text)); }
        finally
        {
            var failures = new List<Exception>();
            foreach (var table in new[] { "APP_ATTACHMENT_LINK", "APP_ATTACHMENT", "APP_SCHEMA" })
            {
                await using var drop = database.CreateCommand();
                drop.CommandText = $"DROP TABLE {table} PURGE";
                try { await drop.ExecuteNonQueryAsync(CancellationToken.None); }
                catch (OracleException error) when (error.Number == 942) { } // The scenario stopped before creating this table.
                catch (Exception error) { failures.Add(error); }
            }
            if (failures.Count > 0) throw new AggregateException("Could not remove all Oracle attachment test tables.", failures);
        }
    }
}
