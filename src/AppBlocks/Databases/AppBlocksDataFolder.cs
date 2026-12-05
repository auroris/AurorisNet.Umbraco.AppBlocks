using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;

namespace AurorisNet.AppBlocks.Databases;

/// <summary>
/// The folder AppBlocks keeps its settings files and local databases in: App_Data under AppBlocks:DataRoot, or under the site's
/// content root when that is not set. The probe writes and deletes one empty file, so it is cheap and leaves nothing behind.
/// </summary>
internal static class AppBlocksDataFolder
{
    internal const string Setting = "AppBlocks:DataRoot";

    internal static IEnumerable<string> Problems(IConfiguration configuration, IWebHostEnvironment environment)
    {
        var configured = configuration[Setting];
        if (!string.IsNullOrWhiteSpace(configured) && !Directory.Exists(configured))
            return [$"{Setting} names {configured}, which does not exist. Create that folder, or correct {Setting} in the site's configuration."];
        var root = string.IsNullOrWhiteSpace(configured) ? environment.ContentRootPath : configured;
        var appData = Path.Combine(root, "App_Data");
        var folder = Path.Combine(appData, "AppBlocks");
        // The folders are made on first save, so the nearest one that exists is where that save would write.
        var probe = Directory.Exists(folder) ? folder : Directory.Exists(appData) ? appData : root;
        try
        {
            using var file = new FileStream(Path.Combine(probe, $".appblocks-health-{Guid.NewGuid():N}.tmp"), FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException)
        {
            return [$"The site cannot write to {probe}, where AppBlocks keeps its settings files ({Setting}, by default the site's App_Data folder). "
                + $"Give the site's account write access to that folder, or set {Setting} to a folder it can write to."];
        }
        return [];
    }
}
