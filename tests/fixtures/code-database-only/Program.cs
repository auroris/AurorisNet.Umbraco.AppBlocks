using System.Reflection;
using AurorisNet.AppBlocks.Code;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Configuration.Models;
using Umbraco.Cms.Core.Sync;
using Umbraco.Cms.Core.Services;
using Umbraco.Extensions;

var root = Environment.GetEnvironmentVariable("APPBLOCKS_PROBE_ROOT")
    ?? throw new InvalidOperationException("APPBLOCKS_PROBE_ROOT is required.");
Directory.CreateDirectory(Path.Combine(root, "wwwroot"));
var codeDirectory = Path.Combine(root, "AppBlocks", "Code");
Directory.CreateDirectory(codeDirectory);
await File.WriteAllTextAsync(Path.Combine(codeDirectory, "FixtureProbe.cs"),
    "public sealed class FixtureProbe { public int Value => 42; }");
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    ApplicationName = typeof(Program).Assembly.GetName().Name,
    ContentRootPath = root,
    EnvironmentName = "Production"
});
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
{
    ["ConnectionStrings:umbracoDbDSN"] = $"Data Source={Path.Combine(root, "umbraco.db")};Cache=Shared;Foreign Keys=True;Pooling=True",
    ["ConnectionStrings:umbracoDbDSN_ProviderName"] = "Microsoft.Data.Sqlite",
    ["Umbraco:CMS:Global:Id"] = Guid.NewGuid().ToString(),
    ["Umbraco:CMS:Global:UseHttps"] = "false",
    ["Umbraco:CMS:ModelsBuilder:ModelsMode"] = "Nothing",
    // Keeps Umbraco's background jobs from writing to the SQLite database during a test, which can stall a request.
    ["Umbraco:CMS:DistributedJobs:Delay"] = "01:00:00",
    ["Umbraco:CMS:Global:DatabaseServerMessenger:TimeBetweenSyncOperations"] = "01:00:00",
    ["Umbraco:CMS:Global:DatabaseServerRegistrar:WaitTimeBetweenCalls"] = "01:00:00",
    ["Umbraco:CMS:Unattended:InstallUnattended"] = "true",
    ["Umbraco:CMS:Unattended:UpgradeUnattended"] = "true",
    ["Umbraco:CMS:Unattended:UnattendedUserName"] = "Database-only probe",
    ["Umbraco:CMS:Unattended:UnattendedUserEmail"] = "probe@example.test",
    ["Umbraco:CMS:Unattended:UnattendedUserPassword"] = "Probe!Database5278",
    ["Umbraco:CMS:TypeFinder:AdditionalAssemblyExclusionEntries:0"] = "Oracle.ManagedDataAccess"
});
builder.Services.Configure<InstallDefaultDataSettings>(Constants.Configuration.NamedOptions.InstallDefaultData.Languages,
    settings => { settings.InstallData = InstallDefaultDataOption.Values; settings.Values = new HashSet<string> { "en" }; });
builder.CreateUmbracoBuilder().AddBackOffice().AddWebsite().AddComposers().Build();
var app = builder.Build();
await app.BootUmbracoAsync();
app.UseUmbraco().WithMiddleware(u => { u.UseBackOffice(); u.UseWebsite(); })
    .WithEndpoints(u => { u.UseBackOfficeEndpoints(); u.UseWebsiteEndpoints(); });
app.MapGet("/probe", async (CodeCompilation compilation, IActionDescriptorCollectionProvider actions) =>
{
    static bool CanLoad(string name)
    {
        try { Assembly.Load(new AssemblyName(name)); return true; }
        catch (Exception e) when (e is FileNotFoundException or FileLoadException or BadImageFormatException) { return false; }
    }
    var controllers = actions.ActionDescriptors.Items
        .Select(a => a.RouteValues.TryGetValue("controller", out var controller) ? controller : null).Distinct().ToArray();
    var status = await compilation.CompileAsync("fixture", CancellationToken.None, force: true);
    return Results.Json(new
    {
        common = CanLoad("Microsoft.CodeAnalysis"),
        csharp = CanLoad("Microsoft.CodeAnalysis.CSharp"),
        compilation.CanCompile,
        compilation.Availability.Reason,
        version = compilation.Availability.Version?.ToString(),
        compiledProbe = status.Generation > 0 && compilation.Serving.Assembly?.GetType("FixtureProbe") is not null,
        codeController = controllers.Contains("Code"),
        procedureController = controllers.Contains("Procedures")
    });
});
await app.StartAsync();
var upgrade = app.Services.GetServices<IHostedService>().OfType<BackgroundService>()
    .Single(service => service.GetType().Name == "UnattendedUpgradeBackgroundService");
if (upgrade.ExecuteTask is { } task) await task.WaitAsync(TimeSpan.FromSeconds(90));
var runtime = app.Services.GetRequiredService<IRuntimeState>();
if (runtime.Level != RuntimeLevel.Run) throw new InvalidOperationException("Umbraco did not reach the running state.", runtime.BootFailedException);
var addresses = app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>()
    .Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()!.Addresses;
await File.WriteAllTextAsync(Path.Combine(root, "address.tmp"), addresses.Single());
File.Move(Path.Combine(root, "address.tmp"), Path.Combine(root, "address.txt"));
await app.WaitForShutdownAsync();
