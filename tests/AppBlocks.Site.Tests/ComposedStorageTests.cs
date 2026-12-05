using AurorisNet.AppBlocks.Testing;
using System.Text.Json;
using System.Xml.Linq;
using AurorisNet.AppBlocks.InteractiveReports;
using AurorisNet.AppBlocks.InteractiveReports.Connections;
using AurorisNet.AppBlocks.InteractiveReports.Blocks;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.Setup;
using InteractiveReport.AspNetCore;
using InteractiveReport.Core.Model;
using InteractiveReport.Core.SavedReports;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Core.DependencyInjection;
using Umbraco.Cms.Core.Security;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Attachments;
using AurorisNet.AppBlocks.AttachmentsFormComponent;
using AurorisNet.AppBlocks.InteractiveReportsFormComponent;
using AurorisNet.AppBlocks.DataSources;

namespace AurorisNet.AppBlocks.Tests;

public sealed class ComposedStorageTests
{
    private sealed class Environment(string root) : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = typeof(ComposedStorageTests).Assembly.GetName().Name!;
        public string EnvironmentName { get; set; } = "Development";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = root;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }

    /// <summary>A node of the given document type, as a URL segment provider reads it: its type's alias and its key.</summary>
    private static Umbraco.Cms.Core.Models.IContentBase Node(string alias, Guid key)
        => Answering<Umbraco.Cms.Core.Models.IContentBase>.With(new() { ["get_ContentType"] = Answering<Umbraco.Cms.Core.Models.ISimpleContentType>.With(new() { ["get_Alias"] = alias }), ["get_Key"] = key });

    /// <summary>An interface whose members answer from a table by name; any other member throws.</summary>
    public class Answering<T> : System.Reflection.DispatchProxy where T : class
    {
        private Dictionary<string, object?> answers = [];

        public static T With(Dictionary<string, object?> answers)
        {
            var proxy = Create<T, Answering<T>>();
            ((Answering<T>)(object)proxy).answers = answers;
            return proxy;
        }

        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
            => answers.TryGetValue(method!.Name, out var answer) ? answer : throw new NotSupportedException(method.Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Registration_shares_application_storage_and_respects_explicit_store_overrides(bool separateStores)
    {
        var root = SiteDiagnostics.CreateTempSubdirectory("appblocks-companion-").FullName;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["ConnectionStrings:umbracoDbDSN"] = "Data Source=" + Path.Combine(root, "cms.db"),
            ["ConnectionStrings:umbracoDbDSN_ProviderName"] = "Microsoft.Data.Sqlite",
            ["Attachments:Connection"] = separateStores ? "AttachmentsDb" : null,
            ["InteractiveReport:SavedReports:DataSource"] = separateStores ? "CustomReports" : null,
            ["ConnectionStrings:CustomReports"] = "Data Source=" + Path.Combine(root, "custom-reports.db"),
            ["ConnectionStrings:CustomReports_ProviderName"] = "Microsoft.Data.Sqlite",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization();
        services.AddHttpContextAccessor();
        services.AddSingleton<IConfiguration>(configuration);
        var environment = new Environment(root);
        services.AddSingleton<IWebHostEnvironment>(environment);
        services.AddSingleton<IHostEnvironment>(environment);
        services.AddSingleton<IPublicAccessChecker>(_ => null!); // Only the registration is needed here.
        var assemblies = new DefaultUmbracoAssemblyProvider(typeof(ComposedStorageTests).Assembly, NullLoggerFactory.Instance);
        var finder = new TypeFinder(NullLogger<TypeFinder>.Instance, assemblies, null, null);
        var loader = new TypeLoader(finder, NullLogger<TypeLoader>.Instance, [typeof(UmbracoBuilder).Assembly]);
        var builder = new UmbracoBuilder(services, configuration, loader);
        builder.AddAppBlocks(connections => connections.AddConnection("Before", _ => new SqliteConnection("Data Source=:memory:")));
        Assert.DoesNotContain(services, d => d.ServiceType.Namespace?.StartsWith("InteractiveReport") == true);
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IAppBlockPlugin) && d.ImplementationType == typeof(InteractiveReportBlock));
        var coreDefinitionCount = services.Count(d => d.ServiceType == typeof(PackageDefinitions));
        builder.AddAppBlocksInteractiveReports(reports => reports.AddConnection("Legacy", _ => new SqliteConnection("Data Source=:memory:")));
        builder.AddInteractiveReportsFormComponent();
        builder.AddAttachments();
        builder.AddAttachmentsFormComponent();
        var count = services.Count;
        builder.AddAppBlocksInteractiveReports();
        builder.AddInteractiveReportsFormComponent();
        builder.AddAttachments();
        builder.AddAttachmentsFormComponent();
        builder.AddAppBlocks(connections => connections.AddConnection("After", _ => new SqliteConnection("Data Source=:memory:"))
            .AddConnection("Declared", _ => new SqliteConnection("Data Source=:memory:"), DatabaseDialect.Oracle11g));
        Assert.Equal(count, services.Count);
        // Alongside the default packs, the report provider, report block, group picker and attachment block each own definitions.
        Assert.Equal(coreDefinitionCount + 4, services.Count(d => d.ServiceType == typeof(PackageDefinitions)));
        Assert.Single(services, d => d.ServiceType == typeof(IAppBlockPlugin) && d.ImplementationType == typeof(InteractiveReportBlock));
        // This storage fixture has no running Umbraco host or virtual-path URL rewriting.
        services.AddSingleton(AurorisNet.AppBlocks.Tests.TestStubs.Stub<Umbraco.Cms.Core.Hosting.IHostingEnvironment>((method, _) => method.Name == "get_ApplicationVirtualPath" ? "/" : throw new NotSupportedException(method.Name)));
        // The backoffice reports follow the options, so code can turn them on as configuration can.
        if (separateStores) services.Configure<AppBlocksOptions>(options => options.IncludeBackOfficeReports = true);
        using var provider = services.BuildServiceProvider();
        Assert.Equal(separateStores, provider.GetRequiredService<IOptions<InteractiveReportOptions>>().Value.Reports.ContainsKey(AurorisNet.AppBlocks.InteractiveReports.Reports.RecentPagesReport.Name));
        var compiler = provider.GetRequiredService<ReportDefinitionCompiler>();
        var application = provider.GetRequiredService<IApplicationConnectionFactory>();
        foreach (var name in new[] { "Before", "After", "Legacy", "UmbracoDb", "AppBlocksDb", "AttachmentsDb" }) {
            Assert.Equal(DatabaseDialect.Sqlite, application.Dialect(name));
            using var connection = application.CreateConnection(name);
            Assert.IsType<SqliteConnection>(connection);
            Assert.Equal(ReportDialect.Sqlite, compiler.Compile(name, new ReportDefinition { Connection = name, Sql = "SELECT 1 AS id" }).Dialect);
        }
        Assert.NotNull(provider.GetRequiredService<DataSourceRuntime>());
        // Registered before or after the companion, a connection is in the one list and its dialect reaches the engine.
        var listed = provider.GetRequiredService<ConnectionCatalog>().List();
        foreach (var name in new[] { "Before", "After" }) Assert.Equal(new ConnectionInfo(name, name, "sqlite", false, true), Assert.Single(listed, c => c.Name == name));
        Assert.Equal("oracle11g", Assert.Single(listed, c => c.Name == "Declared").Provider);
        Assert.Equal(ReportDialect.Oracle11g, compiler.Compile("Declared", new ReportDefinition { Connection = "Declared", Sql = "SELECT 1 AS id" }).Dialect);
        // A connection only the report builder has stays out of it: forms can open it, as above, but the screens do not offer it.
        Assert.DoesNotContain(listed, c => c.Name == "Legacy");
        // The names the site owns cannot be saved over: the uploads database is listed as managed. The companion reserves none, so
        // ReportsDb is an ordinary name. Report definition nodes get a URL segment of their key, as data source nodes do.
        var catalog = provider.GetRequiredService<ConnectionCatalog>();
        Assert.Contains("managed by the site", (await Assert.ThrowsAsync<ArgumentException>(
            () => catalog.SaveAsync(new("AttachmentsDb", "sqlite", "Data Source=" + Path.Combine(root, "taken.db")), default))).Message);
        await catalog.SaveAsync(new("ReportsDb", "sqlite", "Data Source=" + Path.Combine(root, "reports.db")), default);
        Assert.Contains(catalog.List(), c => c.Name == "ReportsDb");
        var segments = new DataSourceUrlSegmentProvider(provider.GetRequiredService<AppBlocksBuilder>().KeySegmentContentTypes);
        var nodeKey = Guid.NewGuid();
        Assert.Equal("data-source-" + nodeKey.ToString("N"), segments.GetUrlSegment(Node(AurorisNet.AppBlocks.InteractiveReports.DataSources.PublishedReportCatalog.ReportAlias, nodeKey)));
        Assert.Null(segments.GetUrlSegment(Node("article", nodeKey)));
        Assert.Null(new DataSourceUrlSegmentProvider().GetUrlSegment(Node(AurorisNet.AppBlocks.InteractiveReports.DataSources.PublishedReportCatalog.ReportAlias, nodeKey)));
        Assert.NotNull(new DataSourceUrlSegmentProvider().GetUrlSegment(Node(DataSourceSchema.SqlAlias, nodeKey)));

        // Hold the CMS write lock throughout application writes: separate files must not compete for it.
        await using var cms = application.CreateConnection("UmbracoDb");
        await cms.OpenAsync();
        await using var cmsTransaction = await cms.BeginTransactionAsync();
        using var cmsCommand = cms.CreateCommand();
        cmsCommand.Transaction = cmsTransaction;
        cmsCommand.CommandText = "CREATE TABLE CmsOnly (id INTEGER PRIMARY KEY)";
        await cmsCommand.ExecuteNonQueryAsync();
        await using (var data = application.CreateConnection("AppBlocksDb"))
        {
            await data.OpenAsync();
            Assert.Equal(Path.Combine(root, "AppBlocks.sqlite.db"), data.DataSource);
            using var command = data.CreateCommand();
            command.CommandText = "CREATE TABLE Tasks (id INTEGER PRIMARY KEY, title TEXT); INSERT INTO Tasks VALUES (1, 'Application data')";
            await command.ExecuteNonQueryAsync();
        }
        var saved = provider.GetRequiredService<ISavedReportStore>();
        await saved.Create(new SavedReport { ReportName = "tasks", Title = "My tasks", Owner = "test", StateJson = "{}" });
        Assert.Equal("My tasks", Assert.Single(await saved.ListAll()).Title);
        using var scope = provider.CreateScope();
        var uploads = scope.ServiceProvider.GetRequiredService<AttachmentStore>();
        var owner = new AttachmentOwner("tasks", "1");
        var file = await uploads.AddAsync(owner, new("note.txt", "text/plain", [1, 2, 3]), null, null, null, "test", default);
        Assert.Equal(new byte[] { 1, 2, 3 }, (await uploads.ReadAsync(owner, file.Id, default))!.Bytes);
        Assert.Equal(separateStores ? "AttachmentsDb" : "AppBlocksDb", provider.GetRequiredService<IOptions<AttachmentSettings>>().Value.ConnectionName);
        var reportOptions = provider.GetRequiredService<IOptions<InteractiveReportOptions>>().Value;
        Assert.Equal(separateStores ? "CustomReports" : null, reportOptions.SavedReports.DataSource);
        Assert.Equal(separateStores ? null : "AppBlocksDb", reportOptions.SavedReports.Connection);
        await using (var data = application.CreateConnection("AppBlocksDb"))
        {
            await data.OpenAsync();
            using var command = data.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE name IN ('Tasks', 'IR_SAVED_REPORTS', 'APP_ATTACHMENT', 'APP_ATTACHMENT_LINK')";
            Assert.Equal(separateStores ? 1L : 4L, await command.ExecuteScalarAsync());
        }
        Assert.Equal(separateStores, File.Exists(Path.Combine(root, "Attachments.sqlite.db")));
        Assert.Equal(separateStores, File.Exists(Path.Combine(root, "custom-reports.db")));
        cmsCommand.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE name NOT LIKE 'sqlite_%'";
        Assert.Equal(1L, await cmsCommand.ExecuteScalarAsync());
    }

}
