namespace AurorisNet.AppBlocks.Tests;

public sealed class SettingsFileTests
{
    [Fact]
    public async Task SettingsFile_WriteAsync_writes_atomically_and_invalidates_cache()
    {
        var root = SiteDiagnostics.CreateTempSubdirectory("settings-file-").FullName;
        try
        {
            var path = Path.Combine(root, "nested", "settings.json");
            var parses = 0;
            var file = new SettingsFile<string>(() => path, text => { parses++; return text ?? "<none>"; });
            Assert.Equal("<none>", file.Read());
            Assert.Equal("<none>", file.Read());
            Assert.Equal(1, parses);

            await file.WriteAsync("{\"v\":1}");
            Assert.Equal("{\"v\":1}", file.Read());
            Assert.Equal(2, parses);
            Assert.Single(Directory.GetFiles(Path.Combine(root, "nested")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

}
