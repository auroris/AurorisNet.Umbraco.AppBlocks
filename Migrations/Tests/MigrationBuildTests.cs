using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;

namespace AurorisNet.AppBlocks.Tests;

public sealed class MigrationBuildTests
{
    [Theory]
    [InlineData(".", false)]
    [InlineData(".", true)]
    [InlineData("Plugin", false)]
    [InlineData("Plugin", true)]
    public async Task The_consumer_compiles_its_selected_snapshot_and_embeds_all_SQL(string component, bool baseline)
    {
        var root = SiteDiagnostics.CreateTempSubdirectory("migration-build-");
        string[] folders = ["1.0.0-Base", "1.0.0-1.0.1", "1.0.1-Current"];
        foreach (var folder in folders)
        {
            var files = root.CreateSubdirectory(Path.Combine("Migrations", folder, component));
            File.WriteAllText(Path.Combine(files.FullName, folder + ".cs"), "// test");
            File.WriteAllText(Path.Combine(files.CreateSubdirectory("sqlite").FullName, "install.sql"), "-- test");
            if (component != ".")
            {
                var other = root.CreateSubdirectory(Path.Combine("Migrations", folder, "OtherPlugin"));
                File.WriteAllText(Path.Combine(other.FullName, "other.cs"), "// another component");
                File.WriteAllText(Path.Combine(other.FullName, "other.sql"), "-- another component");
            }
        }
        var props = Path.GetFullPath(Path.Combine(ReleaseCheck.FindMigrations(), "../src/AppBlocks/buildTransitive/Migrations.props"));
        var project = Path.Combine(root.FullName, "Consumer.proj");
        new XElement("Project", new XElement("PropertyGroup",
            new XElement("MigrationsDirectory", "$(MSBuildThisFileDirectory)Migrations"),
            new XElement("MigrationsComponent", component),
            new XElement("AppBlocksInstallSnapshot", "1.0.0-Base")),
            new XElement("Import", new XAttribute("Project", props))).Save(project);
        var start = new ProcessStartInfo("dotnet", ["msbuild", project, "-nologo", "-nodeReuse:false",
            "-getProperty:InstallSnapshot", "-getItem:Compile,EmbeddedResource"]) {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        if (baseline) start.ArgumentList.Add("-p:InstallSnapshot=1.0.0-Base");
        using var build = Process.Start(start)!;
        var output = build.StandardOutput.ReadToEndAsync();
        var errors = build.StandardError.ReadToEndAsync();
        await build.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.True(build.ExitCode == 0, await output + Environment.NewLine + await errors);
        using var evaluation = JsonDocument.Parse(await output);
        var selected = baseline ? "1.0.0-Base" : "1.0.1-Current";
        Assert.Equal(selected, evaluation.RootElement.GetProperty("Properties").GetProperty("InstallSnapshot").GetString());
        var items = evaluation.RootElement.GetProperty("Items");
        var compiled = items.GetProperty("Compile").EnumerateArray().Select(file => file.GetProperty("Filename").GetString()).Order().ToArray();
        Assert.Equal(baseline ? [selected] : ["1.0.0-1.0.1", selected], compiled);
        var links = items.GetProperty("EmbeddedResource").EnumerateArray().Select(file => file.GetProperty("Link").GetString()!.Replace('\\', '/')).Order().ToArray();
        var prefix = component == "." ? "" : component + "/";
        Assert.Equal(folders.Select(folder => $"Migrations/{folder}/{prefix}sqlite/install.sql").Order(), links);
    }
}
