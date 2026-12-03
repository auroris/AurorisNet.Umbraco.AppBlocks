namespace AurorisNet.AppBlocks.Tests;

public sealed class ReleaseSchemaTests
{
    [Fact]
    public void Base_and_current_match_for_the_first_release()
    {
        ReleaseCheck.CheckBaseline(MigrationRoot());
        ReleaseCheck.CheckSqlDialects(MigrationRoot(), "AppBlocks.Attachments/Tables", "sqlite", "sqlserver", "oracle", "postgresql");
    }

    private static string MigrationRoot([System.Runtime.CompilerServices.CallerFilePath] string source = "")
        => ReleaseCheck.FindMigrations(source);

    [Fact]
    public void Every_dialect_folder_holds_the_same_run_once_scripts()
    {
        var root = Folder(("sqlite/migrations/0001-base.sql", "-- a"), ("sqlserver/migrations/0001-base.sql", "-- a"), ("sqlite/010-views.sql", "-- views differ freely"),
            ("Views/sqlite/010-views.sql", "-- another schema's folder is not a dialect"));
        SchemaCheck.SameScriptsInEveryDialect(root);

        File.WriteAllText(Path.Combine(root, "sqlite", "migrations", "0002-notes.sql"), "-- b");
        var error = Assert.Throws<SchemaCheckException>(() => SchemaCheck.SameScriptsInEveryDialect(root));
        Assert.EndsWith("Missing: sqlserver/migrations/0002-notes.sql", error.Message);
    }

    /// <summary>A new temporary folder holding the given files, by path relative to it.</summary>
    private static string Folder(params (string Path, string Content)[] files)
    {
        var root = SiteDiagnostics.CreateTempSubdirectory("schema-check-test-").FullName;
        foreach (var (path, content) in files)
        {
            var target = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, content);
        }
        return root;
    }
}
