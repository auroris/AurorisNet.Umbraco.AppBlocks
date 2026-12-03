namespace AurorisNet.AppBlocks.Tests;

public sealed class AttachmentSchemaTests
{
    private const string AttachmentTables = "AppBlocks attachment tables\nThe scripts in the selected installation snapshot under AppBlocks/Attachments/Schema, which the upload store ensures on its connection.";

    private static string AttachmentListing(string dialect)
        => Path.Combine(ReleaseCheck.Snapshot(ReleaseCheck.FindMigrations(), typeof(AurorisNet.AppBlocks.Attachments.AttachmentStore).Assembly), "AppBlocks.Attachments", "Tables", "current", dialect + ".txt");

    [Fact]
    public void The_attachment_scripts_make_the_listed_tables_on_sqlite()
        => SchemaCheck.Sqlite(AurorisNet.AppBlocks.Attachments.AttachmentStore.Schema, AttachmentListing("sqlite"), AttachmentTables);

    [LocalDbFact]
    public void The_attachment_scripts_make_the_listed_tables_on_sql_server()
        => SchemaCheck.SqlServer(AurorisNet.AppBlocks.Attachments.AttachmentStore.Schema, @"Server=(localdb)\MSSQLLocalDB;Integrated Security=true;Connect Timeout=90;TrustServerCertificate=true",
            AttachmentListing("sqlserver"), AttachmentTables);
}
