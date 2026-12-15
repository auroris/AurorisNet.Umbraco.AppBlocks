using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AurorisNet.AppBlocks.Code;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.DataSources;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Services;
using File = System.IO.File;

/// <summary>Installs the optional procedure example into a fresh demo site.</summary>
public sealed class DemoProcedures(IConfiguration configuration, IWebHostEnvironment environment,
    CodeCompilation compilation, IContentService contents, ILogger<DemoProcedures> logger)
{
    private static readonly string[] Names = ["DemoTaskList", "DemoTaskInsert", "DemoTaskUpdate"];

    public async Task SeedAsync(Guid textTypeKey, CancellationToken ct)
    {
        if (!compilation.CanCompile) { logger.LogWarning("The procedure demo needs C# compilation."); return; }
        var root = configuration["AppBlocks:DataRoot"] ?? environment.ContentRootPath;
        var registry = Path.Combine(root, "App_Data", "AppBlocks", "procedures.json");
        if (File.Exists(registry))
        {
            using var existing = JsonDocument.Parse(await File.ReadAllTextAsync(registry, ct));
            if (!existing.RootElement.TryGetProperty("procedures", out var entries) ||
                !Names.All(name => entries.EnumerateArray().Any(e => e.TryGetProperty("name", out var n) && n.GetString() == name)))
            {
                logger.LogWarning("The procedure demo was skipped because the site already has a procedure registry. Register the demo procedures in the editor to use them.");
                return;
            }
        }
        else
        {
            var records = new List<object>();
            foreach (var name in Names)
            {
                using var stream = typeof(DemoProcedures).Assembly.GetManifestResourceStream($"DemoProcedures.{name}.cs.txt")
                    ?? throw new InvalidOperationException($"Missing demo procedure {name}.");
                using var reader = new StreamReader(stream);
                var source = await reader.ReadToEndAsync(ct);
                var path = $"Procedures/{name}.cs";
                var full = compilation.Folder.Resolve(path, true);
                if (File.Exists(full))
                {
                    if (await compilation.Folder.ReadAsync(path, ct) != source)
                        throw new InvalidOperationException($"The demo will not replace the existing file {path}.");
                }
                else await compilation.Folder.WriteAsync(path, source, create: true, ct);
                records.Add(new {
                    name, location = "CSharp", codePath = path,
                    method = name == "DemoTaskList" ? "GET" : null,
                    route = name == "DemoTaskList" ? "demo/tasks" : null,
                    callers = "SignedIn", sourceSha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source)))
                });
            }
            var status = await compilation.CompileAsync("Demo procedure seed", ct, force: true);
            if (!status.Succeeded) throw new InvalidOperationException("The demo procedures could not be compiled.");
            Directory.CreateDirectory(Path.GetDirectoryName(registry)!);
            await using var file = new FileStream(registry, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await JsonSerializer.SerializeAsync(file, new { procedures = records }, new JsonSerializerOptions { WriteIndented = true }, ct);
        }

#pragma warning disable CS0618 // Umbraco content service Save and Publish preserve the normal validation path.
        if (contents.GetById(DemoSeed.Key("procedure-source")) is null)
        {
            var parent = contents.GetRootContent().FirstOrDefault(c => !c.Trashed && c.ContentType.Alias == DataSourceSchema.RootAlias);
            if (parent is null)
            {
                parent = contents.Create("Data sources", Constants.System.Root, DataSourceSchema.RootAlias);
                if (!contents.Save(parent).Success || !contents.Publish(parent, ["*"]).Success)
                    throw new InvalidOperationException("Could not publish the demo data source folder.");
            }
            var source = contents.Create("Demo procedure tasks", parent.Id, DataSourceSchema.SqlAlias);
            source.Key = DemoSeed.Key("procedure-source");
            source.SetValue("alias", "demo.procedure.tasks");
            source.SetValue("connection", ConnectionCatalog.ApplicationConnection);
            source.SetValue("source", "PROCEDURE DemoTaskList");
            source.SetValue("keyColumns", "id");
            source.SetValue("access", "Not public");
            source.SetValue("allowInsert", true);
            source.SetValue("allowUpdate", true);
            source.SetValue("customStatements", "-- insert\nPROCEDURE DemoTaskInsert\n-- update\nPROCEDURE DemoTaskUpdate");
            if (!contents.Save(source).Success || !contents.Publish(source, ["*"]).Success)
                throw new InvalidOperationException("Could not publish the demo procedure data source.");
        }
        if (contents.GetById(DemoSeed.Key("procedure-page")) is null)
        {
            var page = contents.Create("Tasks with procedures", Constants.System.Root, "demoArticle");
            page.Key = DemoSeed.Key("procedure-page");
            page.TemplateId = contents.GetById(DemoSeed.Key("page"))?.TemplateId;
            page.SetValue("mainContent", DemoSeed.PageBlocks("Umbraco.BlockList", textTypeKey, "procedure",
                "demo.procedure.tasks").ToJsonString());
            if (!contents.Save(page).Success || !contents.Publish(page, ["*"]).Success)
                throw new InvalidOperationException("Could not publish the demo procedure page.");
        }
#pragma warning restore CS0618
    }
}
