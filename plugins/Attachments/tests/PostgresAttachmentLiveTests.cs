using Npgsql;

namespace AurorisNet.AppBlocks.Tests;

public sealed class PostgresAttachmentLiveTests
{
    [Fact(Explicit = true)]
    public async Task Attachments_and_competing_quota_writes_use_a_private_schema()
    {
        var supplied = Environment.GetEnvironmentVariable("APPBLOCKS_POSTGRES_ATTACHMENTS_CONNECTION");
        Assert.False(string.IsNullOrWhiteSpace(supplied), "Set APPBLOCKS_POSTGRES_ATTACHMENTS_CONNECTION to a disposable PostgreSQL database with permission to create a schema.");
        var options = new NpgsqlConnectionStringBuilder(supplied) { Pooling = false, Timeout = 10 };
        await using var control = new NpgsqlConnection(options.ConnectionString);
        await control.OpenAsync(TestContext.Current.CancellationToken);
        var schema = "attachment_test_" + Guid.NewGuid().ToString("N");
        await using var command = control.CreateCommand();
        command.CommandText = $"CREATE SCHEMA {schema}";
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        try
        {
            options.SearchPath = schema;
            await AttachmentStoreTests.Exercise(options.ConnectionString, text => new NpgsqlConnection(text));
        }
        finally
        {
            command.CommandText = $"DROP SCHEMA {schema} CASCADE";
            await command.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }
}
