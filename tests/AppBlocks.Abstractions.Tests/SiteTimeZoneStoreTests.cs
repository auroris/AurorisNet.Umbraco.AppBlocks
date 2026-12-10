using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace AurorisNet.AppBlocks.Tests;

public sealed class SiteTimeZoneStoreTests
{
    private sealed class Host(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "Tests";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static SiteTimeZoneStore Store(string root, string? configured = null)
        => new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["AppBlocks:TimeZone"] = configured }).Build(), new Host(root));

    [Theory]
    [InlineData("America/Edmonton", true)]
    [InlineData(" Europe/Paris ", true)]
    [InlineData("UTC", true)]
    [InlineData("Mountain Standard Time", false)]
    [InlineData("Not/AZone", false)]
    [InlineData("localtime", false)]
    [InlineData("America", false)]
    [InlineData("", false)]
    public void Only_IANA_ids_are_accepted(string id, bool found) => Assert.Equal(found, SiteTimeZoneStore.Find(id) is not null);

    [Fact]
    public async Task No_zone_is_set_until_one_is_saved_and_clearing_removes_it()
    {
        var root = Directory.CreateTempSubdirectory("site-time-zone-").FullName;
        try
        {
            var store = Store(root);
            Assert.Null(store.SiteTimeZone);
            Assert.False(store.IsConfigured);
            await store.SaveAsync("America/Edmonton");
            Assert.Equal("America/Edmonton", store.SiteTimeZone?.Id);
            Assert.True(File.Exists(Path.Combine(root, "App_Data", "AppBlocks", "site.json")));
            // Another instance, as another request's or a restarted process's would be, reads the saved file.
            Assert.Equal("America/Edmonton", Store(root).SiteTimeZone?.Id);
            await Assert.ThrowsAsync<ArgumentException>(() => store.SaveAsync("Mountain Standard Time"));
            Assert.Equal("America/Edmonton", store.SiteTimeZone?.Id);
            await store.SaveAsync("");
            Assert.Null(store.SiteTimeZone);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData("{\"timeZone\":5}")]
    [InlineData("not json")]
    [InlineData("")]
    public void A_malformed_saved_file_sets_no_zone(string text)
    {
        var root = Directory.CreateTempSubdirectory("site-time-zone-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "App_Data", "AppBlocks"));
            File.WriteAllText(Path.Combine(root, "App_Data", "AppBlocks", "site.json"), text);
            Assert.Null(Store(root).SiteTimeZone);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Configuration_wins_and_the_screen_cannot_change_it()
    {
        var root = Directory.CreateTempSubdirectory("site-time-zone-").FullName;
        try
        {
            await Store(root).SaveAsync("Europe/Paris");
            var store = Store(root, "America/Edmonton");
            Assert.True(store.IsConfigured);
            Assert.Equal("America/Edmonton", store.SiteTimeZone?.Id);
            var error = await Assert.ThrowsAsync<ArgumentException>(() => store.SaveAsync("Asia/Tokyo"));
            Assert.Contains("configuration", error.Message);
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
