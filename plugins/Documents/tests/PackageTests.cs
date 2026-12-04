using AurorisNet.AppBlocks.Setup;
using System.Xml.Linq;
using Microsoft.Extensions.FileProviders;
using AurorisNet.AppBlocks.Documents.PaperReports;
using AurorisNet.AppBlocks.DocumentOutput;

namespace AurorisNet.AppBlocks.Documents.Tests;

public sealed class PackageTests
{
    [Fact]
    public void Engine_is_independent_of_AppHost_and_InteractiveReports_and_schema_preserves_existing_content()
    {
        var assembly = typeof(AppBlocksDocumentsExtensions).Assembly;
        Assert.Equal("AppBlocks.Documents", typeof(PaperReportRenderer).Assembly.GetName().Name);
        Assert.DoesNotContain(assembly.GetReferencedAssemblies(), name => name.Name == "UmbracoAppHost"
            || name.Name!.StartsWith("InteractiveReport", StringComparison.Ordinal)
            || name.Name == "AppBlocks.InteractiveReports");
        using var stream = new ManifestEmbeddedFileProvider(assembly).GetFileInfo("Schema/ContentTypes/paperreport.xml").CreateReadStream();
        var xml = XElement.Load(stream);
        Assert.Equal("paperReport", PackageDefinitions.Alias(xml));
        Assert.Equal("d37dd9c4-23b9-4299-ae83-5bf6a943a842", PackageDefinitions.Key(xml).ToString());
        Assert.Empty(xml.Element("Info")!.Element("AllowedTemplates")!.Elements());
        Assert.Equal("True", xml.Element("Info")!.Element("AllowAtRoot")!.Value);
    }

    [Fact]
    public void Document_links_preserve_the_virtual_path_and_follow_configured_api_root()
    {
        IAppDocumentLinks links = new DocumentLinks();
        var key = Guid.NewGuid();
        Assert.Equal($"/portal/api/paper-reports/{key}", links.Url(key, "/portal"));
        Assert.Equal("AppBlocks.Abstractions", typeof(IAppDocumentLinks).Assembly.GetName().Name);

        var custom = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [AppBlocksRoutes.Setting] = "/services" }).Build();
        Assert.Equal($"/portal/services/paper-reports/{key}", new DocumentLinks(custom).Url(key, "/portal"));
        Assert.Equal("/services/paper-reports/{key:guid}", DocumentLinks.RouteFor(custom));
    }
}
