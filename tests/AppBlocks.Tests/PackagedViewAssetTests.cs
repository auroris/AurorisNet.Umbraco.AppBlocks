using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>
/// Every script and stylesheet any package's Razor views emit, the core's, each component's and each plugin's, must be a file one of
/// the packages ships under its wwwroot folder, so no page asks for a file that is not there.
/// </summary>
public sealed partial class PackagedViewAssetTests
{
    [GeneratedRegex(@"App_Plugins/[^""'<>\s)@]+?\.(?:js|css|mjs)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AssetPath();

    private static string Root([CallerFilePath] string source = "")
    {
        for (var dir = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(source))!); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "Migrations")) && Directory.Exists(Path.Combine(dir.FullName, "components"))) return dir.FullName;
        throw new DirectoryNotFoundException($"No repository root above {source}.");
    }

    /// <summary>The package source folders: src/*, components/*/src and plugins/*/src.</summary>
    private static IEnumerable<string> Packages(string root)
        => Directory.EnumerateDirectories(Path.Combine(root, "src"))
            .Concat(new[] { "components", "plugins" }.SelectMany(group => Directory.EnumerateDirectories(Path.Combine(root, group)))
                .Select(package => Path.Combine(package, "src")))
            .Where(Directory.Exists);

    private static IEnumerable<string> Files(string directory, string pattern)
    {
        foreach (var file in Directory.EnumerateFiles(directory, pattern)) yield return file;
        foreach (var child in Directory.EnumerateDirectories(directory))
            if (Path.GetFileName(child) is not ("bin" or "obj" or "node_modules" or "artifacts" or "TestResults"))
                foreach (var file in Files(child, pattern)) yield return file;
    }

    [Fact]
    public void Every_script_and_stylesheet_any_packages_view_emits_is_shipped()
    {
        var root = Root();
        var packages = Packages(root).ToArray();
        var wwwroots = packages.Select(package => Path.Combine(package, "wwwroot")).Where(Directory.Exists).ToArray();
        Assert.NotEmpty(wwwroots);
        var views = packages.SelectMany(package => Files(package, "*.cshtml")).ToArray();
        var paths = views.SelectMany(view => AssetPath().Matches(File.ReadAllText(view)).Select(match => (View: view, Path: match.Value))).ToArray();
        // The core's runtime and the components that bring their own scripts all show up, so a pattern that stopped matching would be noticed.
        foreach (var expected in new[] { "runtime.js", "runtime.css", "tabular.js", "schedule.js", "attachments.js", "reports.js", "anti-spam.js", "account-picker.js", "shuttle-field.js", "color-field.js" })
            Assert.Contains(paths, item => item.Path.EndsWith("/" + expected, StringComparison.Ordinal));

        var missing = paths.Where(item => !wwwroots.Any(wwwroot => File.Exists(Path.Combine(wwwroot, item.Path.Replace('/', Path.DirectorySeparatorChar)))))
            .Select(item => $"{Path.GetRelativePath(root, item.View)}: {item.Path}").Distinct().ToArray();
        Assert.True(missing.Length == 0, "Views emit assets that no package's wwwroot ships: " + string.Join(", ", missing));
    }
}
