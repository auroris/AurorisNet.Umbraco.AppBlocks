using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml.Linq;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>Publish and boot an actual host with no Roslyn references, using isolated build outputs.</summary>
[Collection("Standalone Umbraco")]
[Trait("Category", "Site")]
public sealed class CodeDatabaseOnlyTests
{
    private static string Repository([CallerFilePath] string file = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "../../.."));

    private static Process Start(string directory, IEnumerable<string> arguments, string? probeRoot = null)
    {
        var info = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        if (probeRoot != null) info.Environment["APPBLOCKS_PROBE_ROOT"] = probeRoot;
        return Process.Start(info) ?? throw new InvalidOperationException("Could not start dotnet.");
    }

    private static async Task Run(string directory, params string[] arguments)
    {
        using var process = Start(directory, arguments);
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(8)); }
        catch { if (!process.HasExited) process.Kill(entireProcessTree: true); throw; }
        Assert.True(process.ExitCode == 0, await stdout + Environment.NewLine + await stderr);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Published_host_loads_controllers_with_the_sites_compiler(bool compilerFromUmbraco)
    {
        var root = Directory.CreateTempSubdirectory("appblocks-no-roslyn-").FullName;
        var repo = Repository();
        var artifacts = Path.Combine(root, "artifacts");
        var published = Path.Combine(root, "published");
        var feed = Path.Combine(root, "packages");
        var site = Path.Combine(root, "site");
        var version = "0.1.0-probe." + Guid.NewGuid().ToString("N");
        try
        {
            await Run(repo, "publish", "tests/fixtures/code-database-only/CodeDatabaseOnly.csproj",
                "-c", "Release", "--artifacts-path", artifacts, "-o", published, "--nologo",
                "-p:NuGetAudit=false", "-p:CompressionEnabled=false", "-p:Version=" + version, "-m:1");
            Assert.Empty(Directory.GetFiles(published, "Microsoft.CodeAnalysis*.dll", SearchOption.AllDirectories));
            using (var deps = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(published, "CodeDatabaseOnly.deps.json"))))
                Assert.DoesNotContain(deps.RootElement.GetProperty("libraries").EnumerateObject(),
                    library => library.Name.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal));

            await Run(repo, "pack", "plugins/Code/src/AppBlocks.Code.csproj", "-c", "Release",
                "--no-build", "--no-restore", "--artifacts-path", artifacts, "-o", feed, "--nologo",
                "-p:CompressionEnabled=false", "-p:Version=" + version, "-m:1");
            using (var package = ZipFile.OpenRead(Assert.Single(Directory.GetFiles(feed, "*.nupkg"))))
            {
                var nuspec = Assert.Single(package.Entries, e => e.FullName.EndsWith(".nuspec", StringComparison.Ordinal));
                using var stream = nuspec.Open();
                var xml = XDocument.Load(stream);
                Assert.DoesNotContain(xml.Descendants().Where(e => e.Name.LocalName == "dependency"),
                    e => ((string?)e.Attribute("id"))?.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal) == true);
                Assert.DoesNotContain(package.Entries, e => e.FullName.EndsWith(".dll", StringComparison.Ordinal)
                    && Path.GetFileName(e.FullName).StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal));
            }

            if (compilerFromUmbraco)
            {
                foreach (var project in new[] { "src/AppBlocks/AppBlocks.csproj", "src/AppBlocks.Abstractions/AppBlocks.Abstractions.csproj" })
                    await Run(repo, "pack", project, "-c", "Release", "--no-build", "--no-restore",
                        "--artifacts-path", artifacts, "-o", feed, "--nologo", "-p:CompressionEnabled=false",
                        "-p:Version=" + version, "-m:1");

                // Consume the packed plugin and its packed dependencies as an AppHost-style site would.
                // This project has no direct Roslyn reference.
                var consumerArtifacts = Path.Combine(root, "consumer-artifacts");
                published = Path.Combine(root, "consumer-published");
                await Run(repo, "publish", "tests/fixtures/code-database-only/CodeDatabaseOnly.csproj",
                    "-c", "Release", "--artifacts-path", consumerArtifacts, "-o", published, "--nologo",
                    "-p:NuGetAudit=false", "-p:CompressionEnabled=false", "-m:1",
                    "-p:AppBlocksPackageVersion=" + version, "-p:CompilerFromUmbraco=true",
                    "-p:RestoreAdditionalProjectSources=" + feed);
                using var assets = JsonDocument.Parse(await File.ReadAllTextAsync(
                    Path.Combine(consumerArtifacts, "obj", "CodeDatabaseOnly", "project.assets.json")));
                var dependencies = assets.RootElement.GetProperty("project").GetProperty("frameworks")
                    .GetProperty("net10.0").GetProperty("dependencies");
                Assert.True(dependencies.TryGetProperty("Umbraco.Cms.DevelopmentMode.Backoffice", out _));
                Assert.False(dependencies.TryGetProperty("Microsoft.CodeAnalysis.CSharp", out _));
                Assert.False(dependencies.TryGetProperty("Microsoft.CodeAnalysis.Common", out _));
                Assert.NotEmpty(Directory.GetFiles(published, "Microsoft.CodeAnalysis.CSharp.dll", SearchOption.AllDirectories));
            }

            using var host = Start(published, [Path.Combine(published, "CodeDatabaseOnly.dll")], site);
            var output = host.StandardOutput.ReadToEndAsync();
            var errors = host.StandardError.ReadToEndAsync();
            try
            {
                var addressFile = Path.Combine(site, "address.txt");
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                while (!File.Exists(addressFile) && !host.HasExited)
                    await Task.Delay(250, timeout.Token);
                if (host.HasExited)
                    throw new InvalidOperationException("The cold host exited before becoming ready." + Environment.NewLine + await output + Environment.NewLine + await errors);
                var address = await File.ReadAllTextAsync(addressFile, timeout.Token);
                using var client = new HttpClient { BaseAddress = new Uri(address) };
                var probe = await client.GetFromJsonAsync<JsonElement>("/probe", timeout.Token);
                Assert.Equal(compilerFromUmbraco, probe.GetProperty("common").GetBoolean());
                Assert.Equal(compilerFromUmbraco, probe.GetProperty("csharp").GetBoolean());
                Assert.Equal(compilerFromUmbraco, probe.GetProperty("canCompile").GetBoolean());
                Assert.Equal(compilerFromUmbraco, probe.GetProperty("compiledProbe").GetBoolean());
                if (compilerFromUmbraco)
                    Assert.True(Version.Parse(probe.GetProperty("version").GetString()!) >= new Version(5, 0));
                else
                    Assert.Contains("compiler", probe.GetProperty("reason").GetString()!, StringComparison.OrdinalIgnoreCase);
                Assert.True(probe.GetProperty("codeController").GetBoolean());
                Assert.True(probe.GetProperty("procedureController").GetBoolean());
            }
            finally
            {
                if (!host.HasExited) host.Kill(entireProcessTree: true);
                await host.WaitForExitAsync();
                await output;
                await errors;
            }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
