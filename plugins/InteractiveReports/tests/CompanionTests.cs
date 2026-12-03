using AurorisNet.AppBlocks.Testing;
using System.Text.Json;
using System.Xml.Linq;
using AurorisNet.AppBlocks.InteractiveReports.Connections;
using AurorisNet.AppBlocks.InteractiveReports.Blocks;
using AurorisNet.AppBlocks.Connections;
using InteractiveReport.AspNetCore;
using InteractiveReport.Core.Model;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using AurorisNet.AppBlocks.Blocks;

namespace AurorisNet.AppBlocks.InteractiveReports.Tests;

public sealed class CompanionTests
{
    [Theory]
    [InlineData("oracle11g", ReportDialect.Oracle11g)]
    [InlineData("oracle", ReportDialect.Oracle)]
    public async Task Managed_Oracle_connections_compile_with_the_selected_report_dialect(string token, ReportDialect dialect)
    {
        var root = SiteDiagnostics.CreateTempSubdirectory("appblocks-oracle-reports-").FullName;
        try
        {
            var configuration = new ConfigurationBuilder().Build();
            var catalog = new ConnectionCatalog(configuration, new Environment(root), new EphemeralDataProtectionProvider());
            await catalog.SaveAsync(new("Business", token, "User Id=app;Password=test-secret;Data Source=localhost:1521/FREEPDB1"), default);
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IConfiguration>(configuration);
            services.AddInteractiveReports(configuration);
            using var provider = services.BuildServiceProvider();
            var compiler = provider.GetRequiredService<ReportDefinitionCompiler>();
            var original = new ReportDefinition { Connection = "Business", Sql = "SELECT ID, TITLE FROM ORDERS" };
            var report = compiler.CompileManaged("orders", original, catalog);
            Assert.Equal(dialect, report.Dialect);
            Assert.Null(report.DataSource);
            Assert.Null(report.Provider);
            Assert.DoesNotContain("test-secret", JsonSerializer.Serialize(report));
            Assert.Equal("Business", original.Connection);
            Assert.Null(original.Dialect);
            using var connection = provider.GetRequiredService<InteractiveReport.Core.Execution.IReportConnectionFactory>().CreateConnection(report.Connection);
            Assert.IsType<Oracle.ManagedDataAccess.Client.OracleConnection>(connection);

            await catalog.SaveAsync(new("Business", token == "oracle11g" ? "oracle" : "oracle11g", null), default);
            var changed = compiler.CompileManaged("orders", original, catalog);
            Assert.Equal(dialect == ReportDialect.Oracle11g ? ReportDialect.Oracle : ReportDialect.Oracle11g, changed.Dialect);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private sealed class Environment(string root) : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "AppBlocks.InteractiveReports.Tests";
        public string EnvironmentName { get; set; } = "Development";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = root;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }

    [Fact]
    public void Companion_owns_report_schema_views_and_editors_and_references_AppBlocks()
    {
        Assert.DoesNotContain(typeof(AppBlocksExtensions).Assembly.GetCustomAttributes(typeof(System.Runtime.CompilerServices.InternalsVisibleToAttribute), false)
            .Cast<System.Runtime.CompilerServices.InternalsVisibleToAttribute>(), attribute => attribute.AssemblyName == "AppBlocks.InteractiveReports");
        var assembly = typeof(InteractiveReportsExtensions).Assembly;
        Assert.Contains(assembly.GetReferencedAssemblies(), a => a.Name == "AppBlocks");
        var files = new ManifestEmbeddedFileProvider(assembly);
        using var stream = files.GetFileInfo("Schema/ContentTypes/appreport.config").CreateReadStream();
        var report = XElement.Load(stream);
        Assert.Equal(BlockDefinitionKeys.Key("appReport"), Guid.Parse(report.Attribute("Key")!.Value));
        Assert.Contains(report.Descendants("GenericProperty"), p => p.Element("Alias")!.Value == "dataSource");
        Assert.DoesNotContain(report.Descendants("GenericProperty"), p => p.Element("Alias")!.Value is "reportName" or "sql");
        // InteractiveReportBlock, AppReportDefinitionStore and the block's view read it; Print itself needs the Documents companion.
        var paperReport = Assert.Single(report.Descendants("GenericProperty"), p => p.Element("Alias")!.Value == "paperReport");
        Assert.Equal("19d44ea0-2fc1-9c96-2309-48b710df73a7", paperReport.Element("Key")!.Value);
        Assert.Equal("ae149b4b-f7e2-c6be-9ea4-58e0c3574f6b", paperReport.Element("Definition")!.Value);
        Assert.True(files.GetFileInfo("Schema/ContentTypes/reportdefinition.config").Exists);
        Assert.True(files.GetFileInfo("Views/Partials/blockgrid/Components/appReport.cshtml").Exists);
        Assert.True(files.GetFileInfo("Views/Partials/blocklist/Components/appReport.cshtml").Exists);
        Assert.True(files.GetFileInfo("Views/Partials/ApplicationBlocks/InteractiveReport.cshtml").Exists);
        Assert.True(files.GetFileInfo("Schema/DataTypes/ApplicationReportStartingView.config").Exists);
    }

    [Fact]
    public void A_plugin_participates_in_block_validation_without_changing_the_core_validator()
    {
        var plugin = new TestBlock();
        var key = Guid.NewGuid();
        var json = JsonSerializer.Serialize(new {
            contentData = new[] { new { key, contentTypeKey = BlockDefinitionKeys.Key(plugin.Alias), values = Array.Empty<object>() } },
            layout = new Dictionary<string, object> { ["Umbraco.BlockList"] = new[] { new { contentKey = key } } },
        });
        var validator = new AppBlocksValidator(null!, plugins: [plugin]);
        Assert.Contains("Companion validation reached", validator.Validate(json));
    }

    private sealed class TestBlock : IAppBlockPlugin
    {
        public string Alias => "testCompanion";
        public string ViewPath => "test.cshtml";
        public bool RequiresUser => true;
        public void Validate(JsonElement block, List<string> errors) => errors.Add("Companion validation reached");
    }
}
