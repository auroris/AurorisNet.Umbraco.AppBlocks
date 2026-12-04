using System.Reflection;

namespace AurorisNet.AppBlocks.Testing;

/// <summary>Locates the snapshot selected by the build and verifies the first release's two installers.</summary>
public static class ReleaseCheck
{
    /// <summary>Finds the nearest repository Migrations folder above a source file or directory.</summary>
    public static string FindMigrations([System.Runtime.CompilerServices.CallerFilePath] string source = "")
    {
        var path = Path.GetFullPath(source);
        for (var dir = new DirectoryInfo(Directory.Exists(path) ? path : Path.GetDirectoryName(path)!); dir is not null; dir = dir.Parent)
        {
            var migrations = Path.Combine(dir.FullName, "Migrations");
            if (Directory.Exists(migrations)) return migrations;
        }
        throw new DirectoryNotFoundException($"No Migrations folder above {path}.");
    }

    /// <summary>The native CMS definitions owned by core, components and plugins in the checkout.</summary>
    public static IEnumerable<string> DefinitionFiles(string kind)
    {
        var root = Path.GetDirectoryName(FindMigrations())!;
        var projects = new[] { "components", "plugins" }.SelectMany(group => Directory.EnumerateDirectories(Path.Combine(root, group)))
            .Select(project => Path.Combine(project, "src")).Prepend(Path.Combine(root, "src", "AppBlocks"));
        return projects.Select(project => Path.Combine(project, "Schema", kind)).Where(Directory.Exists)
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.xml"));
    }

    public static string Snapshot(string migrations, Assembly assembly)
    {
        var folder = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "InstallSnapshot").Value!;
        return Path.Combine(migrations, folder);
    }

    /// <summary>Every dialect gets the corresponding SQL files in each snapshot or transition that changes this component.</summary>
    public static void CheckSqlDialects(string migrations, string component, params string[] dialects)
    {
        ArgumentOutOfRangeException.ThrowIfZero(dialects.Length);
        var differences = new List<string>();
        foreach (var folder in Directory.GetDirectories(migrations).Where(path => char.IsAsciiDigit(Path.GetFileName(path)[0])))
        {
            var root = Path.Combine(folder, component);
            var scripts = dialects.Distinct(StringComparer.Ordinal).ToDictionary(dialect => dialect, Files);
            var all = scripts.Values.SelectMany(files => files).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            if (all.Length == 0 && (folder.EndsWith("-Base") || folder.EndsWith("-Current")))
                differences.Add($"Missing SQL installer at {root} for {string.Join(", ", dialects)}.");
            foreach (var (dialect, files) in scripts)
                foreach (var missing in all.Except(files, StringComparer.Ordinal))
                    differences.Add($"Missing: {Path.Combine(root, dialect, missing)}");

            string[] Files(string dialect)
            {
                var directory = Path.Combine(root, dialect);
                return Directory.Exists(directory) ? Directory.GetFiles(directory, "*.sql", SearchOption.AllDirectories)
                    .Select(file => Path.GetRelativePath(directory, file)).Order(StringComparer.Ordinal).ToArray() : [];
            }
        }
        if (differences.Count > 0)
            throw new SchemaCheckException(string.Join(Environment.NewLine, differences.Append("Supply the corresponding SQL for each dialect.")));
    }

    public static void CheckBaseline(string migrations)
    {
        var baseline = Directory.GetDirectories(migrations, "*-Base").Single();
        var current = Directory.GetDirectories(migrations, "*-Current").Single();
        if (Path.GetFileName(current) != Path.GetFileName(baseline).Replace("-Base", "-Current", StringComparison.Ordinal)) return;
        var expected = Files(baseline);
        var actual = Files(current);
        var differences = new List<string>();
        foreach (var name in expected.Except(actual, StringComparer.Ordinal)) differences.Add($"Only in Base: {name}");
        foreach (var name in actual.Except(expected, StringComparer.Ordinal)) differences.Add($"Only in Current: {name}");
        foreach (var name in expected.Intersect(actual, StringComparer.Ordinal))
        {
            var before = File.ReadAllBytes(Path.Combine(baseline, name));
            var after = File.ReadAllBytes(Path.Combine(current, name));
            if (before.AsSpan().SequenceEqual(after)) continue;
            // Installer text follows the same newline and BOM rules as the recorded SQL hashes.
            // Consumer snapshots can also contain document templates and other binary assets.
            if (IsInstallerText(name) &&
                Databases.ApplicationDatabase.MigrationHash(before) == Databases.ApplicationDatabase.MigrationHash(after)) continue;
            differences.Add($"Changed: {name}");
        }
        if (actual.Length == 0) differences.Add("Current is empty. Restore its installation files before copying to Base.");
        if (differences.Count > 0)
        {
            if (actual.Length > 0)
            {
                differences.Add("Review the changes in Current. To mirror it to Base, including deletions, run in PowerShell:");
                differences.Add($"robocopy '{current.Replace("'", "''")}' '{baseline.Replace("'", "''")}' /MIR /IS /IT");
            }
            throw new SchemaCheckException(string.Join(Environment.NewLine, differences));
        }

        static string[] Files(string root) => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(root, file)).Order(StringComparer.Ordinal).ToArray();

        static bool IsInstallerText(string name) => Path.GetExtension(name).ToLowerInvariant() is
            ".config" or ".cs" or ".cshtml" or ".css" or ".html" or ".js" or ".json" or ".md" or ".sql" or ".txt" or ".xml";
    }
}
