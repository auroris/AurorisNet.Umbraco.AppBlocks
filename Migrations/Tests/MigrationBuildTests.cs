using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;

namespace AurorisNet.AppBlocks.Tests;

public sealed class MigrationBuildTests
{
    [Theory]
    [InlineData(".", "")]
    [InlineData(".", "InstallSnapshot")]
    [InlineData(".", "AppBlocksInstallSnapshot")]
    [InlineData("Plugin", "")]
    [InlineData("Plugin", "InstallSnapshot")]
    [InlineData("Plugin", "AppBlocksInstallSnapshot")]
    public async Task The_consumer_compiles_its_selected_snapshot_and_embeds_all_SQL(string component, string baselineProperty)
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
        var properties = new XElement("PropertyGroup",
            new XElement("MigrationsDirectory", "$(MSBuildThisFileDirectory)Migrations"),
            new XElement("MigrationsComponent", component));
        if (baselineProperty == "AppBlocksInstallSnapshot")
            properties.Add(new XElement("AppBlocksInstallSnapshot", "1.0.0-Base"));
        new XElement("Project", properties,
            new XElement("Import", new XAttribute("Project", props))).Save(project);
        var start = new ProcessStartInfo("dotnet", ["msbuild", project, "-nologo", "-nodeReuse:false",
            "-getProperty:InstallSnapshot", "-getItem:Compile,EmbeddedResource"]) {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        var baseline = baselineProperty.Length > 0;
        if (baselineProperty == "InstallSnapshot") start.ArgumentList.Add("-p:InstallSnapshot=1.0.0-Base");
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
        var links = items.GetProperty("EmbeddedResource").EnumerateArray().Select(file => file.GetProperty("Link").GetString()!).Order().ToArray();
        var prefix = component == "." ? "" : component + Path.DirectorySeparatorChar;
        Assert.Equal(folders.Select(folder => Path.Combine("Migrations", folder, $"{prefix}sqlite", "install.sql")).Order(), links);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sdk_project_with_nested_Migrations_compiles_selected_snapshot_without_duplicates_or_base(bool viaTargets)
    {
        var root = SiteDiagnostics.CreateTempSubdirectory("migration-sdk-build-");
        File.WriteAllText(Path.Combine(root.FullName, "Directory.Build.props"), "<Project />");
        File.WriteAllText(Path.Combine(root.FullName, "Directory.Build.targets"), "<Project />");
        File.WriteAllText(Path.Combine(root.FullName, "Host.cs"), "namespace Sample; internal static class Host {}");
        string[] folders = ["1.0.0-Base", "1.0.0-Current"];
        foreach (var folder in folders)
        {
            var files = root.CreateSubdirectory(Path.Combine("Migrations", folder));
            File.WriteAllText(Path.Combine(files.FullName, folder + ".cs"), "namespace Sample; internal static class Step {}");
            File.WriteAllText(Path.Combine(files.CreateSubdirectory("sqlite").FullName, "install.sql"), "-- test");
        }
        var importPath = Path.GetFullPath(Path.Combine(ReleaseCheck.FindMigrations(),
            viaTargets ? "../src/AppBlocks/buildTransitive/AurorisNet.Umbraco.AppBlocks.targets" : "../src/AppBlocks/buildTransitive/Migrations.props"));
        var project = Path.Combine(root.FullName, "Consumer.csproj");
        var sdkProject = new XElement("Project",
            viaTargets ? null : new XAttribute("Sdk", "Microsoft.NET.Sdk"),
            viaTargets ? new XElement("Import", new XAttribute("Project", "Sdk.props"), new XAttribute("Sdk", "Microsoft.NET.Sdk")) : null,
            new XElement("PropertyGroup",
                new XElement("TargetFramework", "net10.0"),
                new XElement("MigrationsDirectory", "$(MSBuildThisFileDirectory)Migrations"),
                new XElement("MigrationsComponent", ".")),
            viaTargets ? new XElement("Import", new XAttribute("Project", "Sdk.targets"), new XAttribute("Sdk", "Microsoft.NET.Sdk")) : null,
            new XElement("Import", new XAttribute("Project", importPath)));
        sdkProject.Save(project);

        var start = new ProcessStartInfo("dotnet", ["msbuild", project, "-nologo", "-nodeReuse:false",
            "-getProperty:InstallSnapshot", "-getItem:Compile,EmbeddedResource"]) {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using var build = Process.Start(start)!;
        var output = build.StandardOutput.ReadToEndAsync();
        var errors = build.StandardError.ReadToEndAsync();
        await build.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.True(build.ExitCode == 0, await output + Environment.NewLine + await errors);
        using var evaluation = JsonDocument.Parse(await output);
        Assert.Equal("1.0.0-Current", evaluation.RootElement.GetProperty("Properties").GetProperty("InstallSnapshot").GetString());
        var items = evaluation.RootElement.GetProperty("Items");
        var compiled = items.GetProperty("Compile").EnumerateArray().Select(file => file.GetProperty("Filename").GetString()).Order().ToArray();
        Assert.Equal(["1.0.0-Current", "Host"], compiled);
        var links = items.GetProperty("EmbeddedResource").EnumerateArray().Select(file => file.GetProperty("Link").GetString()!).Order().ToArray();
        Assert.Equal(folders.Select(folder => Path.Combine("Migrations", folder, "sqlite", "install.sql")).Order(), links);

        // Multiple *-Current directories do not corrupt InstallSnapshot with semicolons before CheckMigrationSnapshot runs.
        root.CreateSubdirectory(Path.Combine("Migrations", "1.0.1-Current"));
        using var ambiguous = Process.Start(new ProcessStartInfo("dotnet", ["msbuild", project, "-nologo", "-nodeReuse:false", "-t:CheckMigrationSnapshot"]) {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        var ambiguousOut = await ambiguous.StandardOutput.ReadToEndAsync() + await ambiguous.StandardError.ReadToEndAsync();
        await ambiguous.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.NotEqual(0, ambiguous.ExitCode);
        Assert.Contains("Migrations must contain exactly one *-Current folder", ambiguousOut);
    }
}
