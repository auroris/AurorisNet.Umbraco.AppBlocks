using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>Every script and stylesheet the component's views emit must be a file shipped under a wwwroot folder of the repository.</summary>
public sealed partial class ViewAssetTests
{
    [GeneratedRegex(@"~/App_Plugins/[^""'<>\s)]+?\.(?:js|css|mjs)", RegexOptions.IgnoreCase)]
    private static partial Regex AssetPath();

    private static string Root([CallerFilePath] string source = "")
    {
        for (var dir = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(source))!); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "Migrations")) && Directory.Exists(Path.Combine(dir.FullName, "components"))) return dir.FullName;
        throw new DirectoryNotFoundException($"No repository root above {source}.");
    }

    private static IEnumerable<string> Wwwroots(string directory)
    {
        foreach (var child in Directory.EnumerateDirectories(directory))
        {
            var name = Path.GetFileName(child);
            if (name is "bin" or "obj" or "node_modules" or "artifacts" or "TestResults" or ".git") continue;
            if (name == "wwwroot") yield return child;
            else foreach (var nested in Wwwroots(child)) yield return nested;
        }
    }

    [Fact]
    public void Every_script_and_stylesheet_a_view_emits_is_shipped()
    {
        var root = Root();
        var views = Directory.EnumerateFiles(Path.Combine(root, "components", "BasicListFormComponents", "src", "Views"), "*.cshtml", SearchOption.AllDirectories).ToArray();
        Assert.NotEmpty(views);
        var wwwroots = new[] { "src", "components", "plugins" }.Select(folder => Path.Combine(root, folder)).Where(Directory.Exists).SelectMany(Wwwroots).ToArray();
        Assert.NotEmpty(wwwroots);
        var paths = views.SelectMany(view => AssetPath().Matches(File.ReadAllText(view)).Select(match => (view, path: match.Value[2..]))).ToArray();
        Assert.NotEmpty(paths);
        var missing = paths.Where(item => !wwwroots.Any(wwwroot => File.Exists(Path.Combine(wwwroot, item.path.Replace('/', Path.DirectorySeparatorChar)))))
            .Select(item => $"{Path.GetFileName(item.view)}: ~/{item.path}").ToArray();
        Assert.True(missing.Length == 0, "Views emit assets that no wwwroot ships: " + string.Join(", ", missing));
    }
}
