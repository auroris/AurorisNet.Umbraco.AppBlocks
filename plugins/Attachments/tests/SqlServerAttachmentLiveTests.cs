using AurorisNet.AppBlocks.Connections;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>Runs the existing SQL Server integration scenarios against an opt-in, disposable database.</summary>
public sealed class SqlServerAttachmentLiveTests(ITestOutputHelper output) : SqlServerLiveFixture(output)
{
    [Fact(Explicit = true)]
    public Task Attachments_support_uploads_renames_owner_isolation_removal_and_purge()
        => Run(connection => AttachmentStoreTests.Exercise(connection, text => new SqlConnection(text)),
            ("TABLE", "APP_ATTACHMENT_LINK"), ("TABLE", "APP_ATTACHMENT"), ("TABLE", "APP_SCHEMA"));

}
