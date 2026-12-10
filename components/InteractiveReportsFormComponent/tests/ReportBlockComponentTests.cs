using AurorisNet.AppBlocks.Setup;
using System.Xml.Linq;
using AurorisNet.AppBlocks.Blocks;
using Microsoft.Extensions.FileProviders;

namespace AurorisNet.AppBlocks.InteractiveReportsFormComponent.Tests;

public sealed class ReportBlockComponentTests
{
    [Fact]
    public void Component_owns_the_report_block_schema_views_and_editors_and_references_the_reports_plugin()
    {
        var assembly = typeof(InteractiveReportsFormComponentExtensions).Assembly;
        Assert.Contains(assembly.GetReferencedAssemblies(), a => a.Name == "AppBlocks.InteractiveReports");
        var files = new ManifestEmbeddedFileProvider(assembly);
        using var stream = files.GetFileInfo("Schema/ContentTypes/appreport.xml").CreateReadStream();
        var report = XElement.Load(stream);
        Assert.Equal(BlockDefinitionKeys.Key("appReport"), PackageDefinitions.Key(report));
        Assert.Contains(report.Descendants("GenericProperty"), p => p.Element("Alias")!.Value == "dataSource");
        Assert.DoesNotContain(report.Descendants("GenericProperty"), p => p.Element("Alias")!.Value is "reportName" or "sql");
        // InteractiveReportBlock, AppReportDefinitionStore and the block's view read it; Print itself needs the Documents companion.
        var paperReport = Assert.Single(report.Descendants("GenericProperty"), p => p.Element("Alias")!.Value == "paperReport");
        Assert.Equal("19d44ea0-2fc1-9c96-2309-48b710df73a7", paperReport.Element("Key")!.Value);
        Assert.Equal("ae149b4b-f7e2-c6be-9ea4-58e0c3574f6b", paperReport.Element("Definition")!.Value);
        Assert.True(files.GetFileInfo("Views/Partials/blockgrid/Components/appReport.cshtml").Exists);
        Assert.True(files.GetFileInfo("Views/Partials/blocklist/Components/appReport.cshtml").Exists);
        Assert.True(files.GetFileInfo("Views/Partials/ApplicationBlocks/InteractiveReport.cshtml").Exists);
        Assert.True(files.GetFileInfo("Schema/DataTypes/ApplicationReportStartingView.xml").Exists);
        Assert.False(files.GetFileInfo("Schema/ContentTypes/reportdefinition.xml").Exists);
        // Report parameters: the block's three settings, and the parameter element its Parameters list holds.
        foreach (var alias in new[] { "parameters", "parameterSource", "downloadOnly" })
            Assert.Equal(BlockDefinitionKeys.Key("appReport:" + alias).ToString(),
                Assert.Single(report.Descendants("GenericProperty"), p => p.Element("Alias")!.Value == alias).Element("Key")!.Value);
        using var parameterStream = files.GetFileInfo("Schema/ContentTypes/appreportparameter.xml").CreateReadStream();
        var parameter = XElement.Load(parameterStream);
        Assert.Equal(BlockDefinitionKeys.Key("appReportParameter"), PackageDefinitions.Key(parameter));
        Assert.Equal(["name", "type", "label", "required", "defaultValue", "listOfValues"], parameter.Descendants("GenericProperty").Select(p => p.Element("Alias")!.Value));
        foreach (var name in new[] { "ApplicationReportParameters", "ApplicationReportParameterType", "ApplicationParameterSource" })
            Assert.True(files.GetFileInfo($"Schema/DataTypes/{name}.xml").Exists, name);
    }
}
