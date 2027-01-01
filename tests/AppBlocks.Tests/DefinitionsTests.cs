using Umbraco.Cms.Core.HealthChecks;
using AurorisNet.AppBlocks.Databases;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using AurorisNet.AppBlocks.Api;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Setup;
using AurorisNet.AppBlocks.Tabular;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.PropertyEditors;
using Umbraco.Cms.Core.Serialization;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Services.OperationStatus;
using Umbraco.Cms.Core.Strings;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>
/// The definitions on a site over time. Reinstall resets every
/// definition to the package without touching content, and Uninstall removes them, refusing while something of the site's depends on them.
/// </summary>
[Collection("Standalone Umbraco")]
public sealed class DefinitionsTests
{
    private const string Api = "/umbraco/management/api/v1/appblocks/definitions";
    private static readonly Guid FormsContainerGrid = Guid.Parse("97b36051-4abe-e750-6667-9cb7ee6a9a99");
    private static readonly string[] CorePackages = ["AppBlocks"];

    /// <summary>What the installer reports for all the packages together.</summary>
    private static DefinitionsPackage Together(DefinitionsStatus status) => new("", "", "", status.Packages.Sum(p => p.Declared), status.Packages.Sum(p => p.Installed),
        [.. status.Packages.SelectMany(p => p.Changed)], status.Packages.Sum(p => p.Unrecorded));

    [Fact]
    public async Task Definition_installation_reserves_the_SQLite_writer_before_reading_package_definitions()
    {
        await using var site = await BlockSite.BootAsync();
        using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var packages = services.GetServices<PackageDefinitions>().ToArray();
        var connection = services.GetRequiredService<IConfiguration>().GetConnectionString("umbracoDbDSN");
        using var other = new SqliteConnection(new SqliteConnectionStringBuilder(connection) { DefaultTimeout = 1 }.ToString());
        other.Open();
        var checkedWriter = false;

        IEnumerable<PackageDefinitions> DuringInstall()
        {
            foreach (var package in packages)
            {
                if (!checkedWriter)
                {
                    // A login on another connection must wait before it can write and invalidate the installer's snapshot.
                    var busy = Assert.Throws<SqliteException>(() => { using var writer = other.BeginTransaction(deferred: false); });
                    Assert.Equal(5, busy.SqliteErrorCode); // SQLITE_BUSY
                    checkedWriter = true;
                }
                yield return package;
            }
        }

        var installer = ActivatorUtilities.CreateInstance<SchemaInstaller>(services, DuringInstall());
        await installer.EnsureAsync(TestContext.Current.CancellationToken);
        Assert.True(checkedWriter);
        using var afterInstall = other.BeginTransaction(deferred: false);
        afterInstall.Commit();
    }

    [Fact]
    public async Task A_definition_whose_properties_share_a_sort_order_is_saved_once_and_then_left_alone()
    {
        var log = new CapturedLog();
        using var loggers = LoggerFactory.Create(logging => logging.AddProvider(log));
        await using var site = await BlockSite.BootAsync(configure: builder => {
            builder.Services.AddSingleton<PackageDefinitions>(new PackageSchemaTests.SharedSortOrders());
            builder.Services.AddSingleton(loggers.CreateLogger<SchemaInstaller>());
        });
        using var scope = site.CreateScope();
        var types = scope.ServiceProvider.GetRequiredService<IContentTypeService>();
        string[] Order() => [.. types.Get("sharedOrders")!.PropertyGroups.Single(group => group.Alias == "content").PropertyTypes!.OrderBy(property => property.SortOrder).Select(property => property.Alias)];
        Assert.Equal(["text", "label", "kind", "last"], Order());
        Assert.Contains(log.Entries, entry => entry.Message.Contains("share sort order 0 on the tab 'content'", StringComparison.Ordinal));

        var installer = scope.ServiceProvider.GetRequiredService<SchemaInstaller>();
        var change = await installer.UpdateAsync(TestContext.Current.CancellationToken);
        Assert.True(change.Updated == 0, string.Join(" ", change.Notes));
        Assert.Empty((await installer.StatusAsync(TestContext.Current.CancellationToken)).Packages.Single(package => package.Name == "Shared sort orders").Changed);

        // The numbers an earlier build saved as the file has them: the next start saves the type once, and the one after it leaves it alone.
        using (var database = new SqliteConnection(scope.ServiceProvider.GetRequiredService<IConfiguration>().GetConnectionString("umbracoDbDSN")))
        {
            database.Open();
            using var command = database.CreateCommand();
            command.CommandText = "UPDATE cmsPropertyType SET sortOrder = 0 WHERE Alias IN ('text', 'label', 'kind', 'other') AND contentTypeId = (SELECT nodeId FROM cmsContentType WHERE alias = 'sharedOrders')";
            Assert.Equal(4, command.ExecuteNonQuery());
        }
        scope.ServiceProvider.GetRequiredService<Umbraco.Cms.Core.Cache.AppCaches>().IsolatedCaches.ClearAllCaches();
        await installer.UpdateAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, (await installer.UpdateAsync(TestContext.Current.CancellationToken)).Updated);
        Assert.Equal(["text", "label", "kind", "last"], Order());
    }

    [Fact]
    public async Task DI_BlockGridAllowance_wires_settings_columnSpans_BlockList_and_publishes_AppBlocksReadyNotification_once()
    {
        var readyCount = 0;
        await using var site = await BlockSite.BootAsync(configure: builder =>
        {
            builder.Services.AddSingleton(new BlockGridAllowance("Custom grid", "customCard",
                SettingsElementTypeAlias: "customCardSettings", ColumnSpanOptions: [12, 6, 4]));
            builder.Services.AddSingleton(new BlockGridAllowance("Custom list", "customCard",
                SettingsElementTypeAlias: "customCardSettings"));
            builder.Services.AddSingleton<INotificationAsyncHandler<AppBlocksReadyNotification>>(
                new ReadyCounter(() => Interlocked.Increment(ref readyCount)));
        });
        using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var types = services.GetRequiredService<IContentTypeService>();
        for (var i = 0; i < 100 && types.Get(DataSourceSchema.SqlAlias) is null; i++) await Task.Delay(100);
        Assert.Equal(1, Volatile.Read(ref readyCount));

        var dataTypes = services.GetRequiredService<IDataTypeService>();
        var serializer = services.GetRequiredService<IConfigurationEditorJsonSerializer>();
        var strings = services.GetRequiredService<IShortStringHelper>();
        var editors = services.GetRequiredService<PropertyEditorCollection>();

        var gridEditor = editors.Single(e => e.Alias == Constants.PropertyEditors.Aliases.BlockGrid);
        var listEditor = editors.Single(e => e.Alias == Constants.PropertyEditors.Aliases.BlockList);
        var grid = new DataType(gridEditor, serializer) { Key = Guid.NewGuid(), Name = "Custom grid", EditorUiAlias = "Umb.PropertyEditorUi.BlockGrid",
            ConfigurationData = gridEditor.GetConfigurationEditor().FromDatabase("""{"gridColumns":12,"blocks":[]}""", serializer) };
        var list = new DataType(listEditor, serializer) { Key = Guid.NewGuid(), Name = "Custom list", EditorUiAlias = "Umb.PropertyEditorUi.BlockList",
            ConfigurationData = listEditor.GetConfigurationEditor().FromDatabase("""{"blocks":[]}""", serializer) };
        Assert.True((await dataTypes.CreateAsync(grid, Constants.Security.SuperUserKey)).Success);
        Assert.True((await dataTypes.CreateAsync(list, Constants.Security.SuperUserKey)).Success);

        var card = new ContentType(strings, -1) { Key = Guid.NewGuid(), Alias = "customCard", Name = "Custom card", IsElement = true };
        Assert.True((await types.CreateAsync(card, Constants.Security.SuperUserKey)).Success);

        // Before settings type exists, block is added without settingsElementTypeKey, with all ColumnSpanOptions.
        JsonObject Config(IDataEditor editor, Guid key) => JsonNode.Parse(editor.GetConfigurationEditor().ToDatabase(dataTypes.GetAsync(key).GetAwaiter().GetResult()!.ConfigurationData, serializer))!.AsObject();
        var gridBlock = Assert.Single(Config(gridEditor, grid.Key)["blocks"]!.AsArray())!.AsObject();
        Assert.Equal([12, 6, 4], gridBlock["columnSpanOptions"]!.AsArray().Select(o => o!["columnSpan"]!.GetValue<int>()).ToArray());
        Assert.Null(gridBlock["settingsElementTypeKey"]);
        var listBlock = Assert.Single(Config(listEditor, list.Key)["blocks"]!.AsArray())!.AsObject();
        Assert.Equal(card.Key.ToString(), listBlock["contentElementTypeKey"]!.GetValue<string>());
        Assert.Null(listBlock["settingsElementTypeKey"]);

        // Saving the settings element type later idempotently wires settingsElementTypeKey on existing blocks!
        var cardSettings = new ContentType(strings, -1) { Key = Guid.NewGuid(), Alias = "customCardSettings", Name = "Custom card settings", IsElement = true };
        Assert.True((await types.CreateAsync(cardSettings, Constants.Security.SuperUserKey)).Success);
        Assert.Equal(cardSettings.Key.ToString(), Assert.Single(Config(gridEditor, grid.Key)["blocks"]!.AsArray())!["settingsElementTypeKey"]!.GetValue<string>());
        Assert.Equal(cardSettings.Key.ToString(), Assert.Single(Config(listEditor, list.Key)["blocks"]!.AsArray())!["settingsElementTypeKey"]!.GetValue<string>());
    }

    private sealed class ReadyCounter(Action onReady) : INotificationAsyncHandler<AppBlocksReadyNotification>
    {
        public Task HandleAsync(AppBlocksReadyNotification notification, CancellationToken cancellationToken) { onReady(); return Task.CompletedTask; }
    }

    [Fact]
    public async Task A_reinstall_resets_the_definitions_while_the_site_keeps_its_content()
    {
        await using var site = await BlockSite.StartAsync();
        using var scope = site.CreateScope();
        var services = scope.ServiceProvider;

        using var admin = await site.SignInAsAdministratorAsync();
        var status = await admin.GetFromJsonAsync<JsonElement>(Api);
        Assert.False(status.GetProperty("uninstalled").GetBoolean());
        // The core and the default packs it installs, each under its own name.
        var packages = status.GetProperty("packages").EnumerateArray().ToArray();
        Assert.Equal(CorePackages, packages.Select(package => package.GetProperty("id").GetString()));
        Assert.True(Assert.Single(packages, package => package.GetProperty("id").GetString() == "AppBlocks").GetProperty("declared").GetInt32() > 30);
        foreach (var package in packages)
        {
            Assert.StartsWith("0.", package.GetProperty("version").GetString());
            Assert.Equal(package.GetProperty("declared").GetInt32(), package.GetProperty("installed").GetInt32());
            Assert.True(package.GetProperty("changed").GetArrayLength() == 0, package.GetProperty("changed").ToString());
            Assert.Equal(0, package.GetProperty("unrecorded").GetInt32());
        }
        var declared = packages.Sum(package => package.GetProperty("declared").GetInt32());

        // What an editor might have done to the package's definitions in the backoffice.
        var types = services.GetRequiredService<IContentTypeService>();
        var dataTypes = services.GetRequiredService<IDataTypeService>();
        var strings = services.GetRequiredService<IShortStringHelper>();
        var form = types.Get("appForm")!;
        var formId = form.Id;
        var headingKey = form.PropertyTypes.Single(p => p.Alias == "heading").Key;
        form.Alias = "siteRenamedForm";
        form.Name = "Site form";
        form.PropertyTypes.Single(p => p.Alias == "heading").Name = "Site heading";
        form.AddPropertyType(new PropertyType(strings, (await dataTypes.GetAsync(form.PropertyTypes.Single(p => p.Alias == "heading").DataTypeKey))!) { Alias = "siteExtra", Name = "Site extra" }, "configuration");
        Assert.True((await types.UpdateAsync(form, Constants.Security.SuperUserKey)).Success);
        var textArea = types.Get("appTextArea")!;
        textArea.Alias = "siteTextArea";
        Assert.True((await types.UpdateAsync(textArea, Constants.Security.SuperUserKey)).Success);
        var siteType = new ContentType(strings, -1) { Alias = "appTextArea", Name = "Site text area", IsElement = true };
        Assert.True((await types.CreateAsync(siteType, Constants.Security.SuperUserKey)).Success);
        var grid = (await dataTypes.GetAsync(FormsContainerGrid))!;
        var gridConfiguration = JsonSerializer.Serialize(grid.ConfigurationData);
        grid.Name = "Site grid";
        grid.ConfigurationData = new Dictionary<string, object> { ["gridColumns"] = 6, ["blocks"] = Array.Empty<object>() };
        Assert.True((await dataTypes.UpdateAsync(grid, Constants.Security.SuperUserKey)).Success);
        var contents = services.GetRequiredService<IContentService>();
        var source = Assert.Single(contents.GetPagedOfTypes([types.Get(DataSourceSchema.SqlAlias)!.Id], 0, 10, out _, null));
        Assert.Equal("orders.lines", source.GetValue<string>("alias"));

        using var response = await admin.PostAsJsonAsync(Api + "/reinstall", new { });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var change = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, change.GetProperty("created").GetInt32());
        Assert.Equal(declared, change.GetProperty("updated").GetInt32());
        Assert.Contains(change.GetProperty("notes").EnumerateArray(), note => note.GetString()!.Contains("'siteExtra'"));
        Assert.Contains(change.GetProperty("notes").EnumerateArray(), note => note.GetString()!.Contains("'Site text area' already uses 'appTextArea'"));
        Assert.Equal("siteTextArea", types.Get(textArea.Key)!.Alias);
        Assert.Equal(siteType.Key, types.Get("appTextArea")!.Key);

        // The same types, by id, as the package has them again.
        var after = types.Get(form.Key)!;
        Assert.Equal(formId, after.Id);
        Assert.Equal("appForm", after.Alias);
        Assert.Equal("Form", after.Name);
        Assert.Equal("Heading", after.PropertyTypes.Single(p => p.Alias == "heading").Name);
        Assert.Equal(headingKey, after.PropertyTypes.Single(p => p.Alias == "heading").Key);
        Assert.False(after.PropertyTypeExists("siteExtra"));
        var gridAfter = (await dataTypes.GetAsync(FormsContainerGrid))!;
        Assert.Equal("AppBlocks: Forms container", gridAfter.Name);
        using (var expected = JsonDocument.Parse(gridConfiguration))
        using (var actual = JsonDocument.Parse(JsonSerializer.Serialize(gridAfter.ConfigurationData)))
            Assert.True(JsonElement.DeepEquals(expected.RootElement, actual.RootElement));
        Assert.Contains(types.Get(DataSourceSchema.RootAlias)!.AllowedContentTypes!, child => child.Alias == DataSourceSchema.SqlAlias);
        foreach (var definition in services.GetServices<PackageDefinitions>().Distinct().SelectMany(s => s.Definitions("ContentTypes")))
            Assert.Null(types.Get(PackageDefinitions.Key(definition))!.ListView);

        // The site's content and its own type, which uses the package's grid, are as they were, and the page still works.
        Assert.Equal("orders.lines", contents.GetById(source.Id)!.GetValue<string>("alias"));
        Assert.Equal(FormsContainerGrid, types.Get(BlockSite.PageAlias)!.PropertyTypes.Single(p => p.Alias == BlockSite.BodyAlias).DataTypeKey);
        var member = site.CreateMember("definitions-" + Guid.NewGuid().ToString("N")[..8], Guid.NewGuid().ToString("N") + "@example.invalid", "Definitions member");
        using var client = await site.SignInMemberAsync(member);
        var lines = await site.Tabular(client, BlockSite.FormPageKey, BlockPages.LinesBlock).ListAsync("id=4");
        Assert.True(lines.IsSuccess, lines.Problem);
        Assert.Equal(2, lines.Rows.Count);
        status = await admin.GetFromJsonAsync<JsonElement>(Api);
        Assert.False(status.GetProperty("uninstalled").GetBoolean());
    }

    [Fact]
    public async Task Startup_repairs_package_changes_and_backoffice_edits_and_respects_site_ownership()
    {
        // The site keeps its own version of the Forms container grid, as a host that imports that data type with its own blocks does.
        await using var site = await BlockSite.BootAsync(configure: builder =>
            ((AurorisNet.AppBlocks.AppBlocksBuilder)builder.Services.Single(d => d.ServiceType == typeof(AurorisNet.AppBlocks.AppBlocksBuilder)).ImplementationInstance!)
                .SiteOwnsDefinition(FormsContainerGrid));
        using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var types = services.GetRequiredService<IContentTypeService>();
        var dataTypes = services.GetRequiredService<IDataTypeService>();
        await WaitForInstallAsync(types);
        var keyValues = services.GetRequiredService<IKeyValueService>();
        var installer = services.GetRequiredService<SchemaInstaller>();
        var schemas = services.GetServices<PackageDefinitions>().Distinct().ToArray();
        var schema = schemas.Single(s => s.Assembly == typeof(AppBlocksExtensions).Assembly);
        var declared = schemas.Sum(s => s.Definitions("ContentTypes").Concat(s.Definitions("DataTypes")).Count());
        async Task<DefinitionsPackage> StatusAsync() => Together(await installer.StatusAsync(default));
        async Task RenameAsync(string alias, string name)
        {
            var type = types.Get(alias)!;
            type.Name = name;
            Assert.True((await types.UpdateAsync(type, Constants.Security.SuperUserKey)).Success);
        }

        // A new site records each definition as the build has it, whatever the layout of its file.
        var formDefinition = schema.Definitions("ContentTypes").Single(d => PackageDefinitions.Alias(d) == "appForm");
        var formRecord = SchemaInstaller.RecordKey(PackageDefinitions.Key(formDefinition));
        Assert.Equal(SchemaInstaller.Fingerprint(formDefinition), keyValues.GetValue(formRecord));
        foreach (var definition in schemas.SelectMany(s => s.Definitions("ContentTypes")))
            Assert.Null(types.Get(PackageDefinitions.Key(definition))!.ListView);

        // Startup clears invalid and locally assigned list views on package types.
        var brokenSources = types.Get(DataSourceSchema.RootAlias)!;
        brokenSources.ListView = Guid.Empty;
        Assert.True((await types.UpdateAsync(brokenSources, Constants.Security.SuperUserKey)).Success);
        var customEndpoints = types.Get("apiEndpoints")!;
        customEndpoints.ListView = Constants.DataTypes.Guids.ListViewContentGuid;
        Assert.True((await types.UpdateAsync(customEndpoints, Constants.Security.SuperUserKey)).Success);
        await installer.EnsureAsync(default);
        Assert.Null(types.Get(DataSourceSchema.RootAlias)!.ListView);
        Assert.Null(types.Get("apiEndpoints")!.ListView);
        foreach (var definition in schemas.SelectMany(s => s.Definitions("ContentTypes").Concat(s.Definitions("DataTypes"))))
        {
            var indented = definition.ToString();
            Assert.Equal(SchemaInstaller.Fingerprint(definition), SchemaInstaller.Fingerprint(System.Xml.Linq.XElement.Parse(indented.Replace("\r\n", "\n"))));
            Assert.Equal(SchemaInstaller.Fingerprint(definition), SchemaInstaller.Fingerprint(System.Xml.Linq.XElement.Parse(indented.Replace("\r\n", "\n").Replace("\n", "\r\n"))));
        }
        var status = await StatusAsync();
        Assert.Empty(status.Changed);
        Assert.Equal(0, status.Unrecorded);

        // As if an earlier build had installed another definition of the form and of the grid, and an administrator renamed two types
        // and the grid since.
        keyValues.SetValue(formRecord, new string('0', 64));
        keyValues.SetValue(SchemaInstaller.RecordKey(FormsContainerGrid), new string('0', 64));
        await RenameAsync("appForm", "Site form");
        await RenameAsync("appText", "Site text");
        var grid = (await dataTypes.GetAsync(FormsContainerGrid))!;
        grid.Name = "Site grid";
        Assert.True((await dataTypes.UpdateAsync(grid, Constants.Security.SuperUserKey)).Success);

        var comparison = (await dataTypes.GetAsync("AppBlocks: Field comparison"))!;
        comparison.Name = "Edited comparison";
        var editor = comparison.Editor!.GetConfigurationEditor();
        var serializer = services.GetRequiredService<IConfigurationEditorJsonSerializer>();
        var original = editor.ToDatabase(comparison.ConfigurationData, serializer);
        comparison.ConfigurationData = editor.FromDatabase("{}", serializer);
        Assert.True((await dataTypes.UpdateAsync(comparison, Constants.Security.SuperUserKey)).Success);
        Assert.Contains("AppBlocks: Field comparison", (await StatusAsync()).Changed);
        Assert.Contains("Text box", (await StatusAsync()).Changed);

        // Deleting one component's type leaves its package record behind. Startup must restore the type by its original key.
        var timeKey = types.Get("appTime")!.Key;
        Assert.Equal(ContentTypeOperationStatus.Success, await types.DeleteAsync(timeKey, Constants.Security.SuperUserKey));
        Assert.NotNull(keyValues.GetValue(SchemaInstaller.RecordKey(timeKey)));
        await installer.EnsureAsync(default);
        Assert.Equal("appTime", types.Get(timeKey)!.Alias);
        Assert.Equal("Form", types.Get("appForm")!.Name);
        Assert.Equal("Text box", types.Get("appText")!.Name);
        var repaired = (await dataTypes.GetAsync(comparison.Key))!;
        Assert.Equal("AppBlocks: Field comparison", repaired.Name);
        Assert.Equal(original, editor.ToDatabase(repaired.ConfigurationData, serializer));
        Assert.Equal(SchemaInstaller.Fingerprint(formDefinition), keyValues.GetValue(formRecord));
        Assert.Empty((await StatusAsync()).Changed);
        var nothing = await installer.UpdateAsync(default);
        Assert.True(nothing.Created == 0 && nothing.Updated == 0, $"{nothing.Updated} updates. " + string.Join(" ", nothing.Notes));

        // Missing package records can be restored without rewriting matching definitions.
        using (var database = services.GetRequiredService<Umbraco.Cms.Infrastructure.Scoping.IScopeProvider>().CreateScope(autoComplete: true))
            database.Database.Execute("DELETE FROM umbracoKeyValue WHERE [key] LIKE @0", SchemaInstaller.RecordPrefix + "%");
        services.GetRequiredService<Umbraco.Cms.Core.Cache.AppCaches>().IsolatedCaches.ClearAllCaches();
        Assert.Equal(declared - 1, (await StatusAsync()).Unrecorded);
        Assert.Equal("Text box", types.Get("appText")!.Name);
        var update = await installer.UpdateAsync(default);
        Assert.Equal((0, 0), (update.Created, update.Updated));
        Assert.Equal("Text box", types.Get("appText")!.Name);
        status = await StatusAsync();
        Assert.Equal((0, 0), (status.Changed.Count, status.Unrecorded));

        // The grid the site keeps its own version of stayed the site's throughout, and a reinstall leaves it too and says so.
        Assert.Equal("Site grid", (await dataTypes.GetAsync(FormsContainerGrid))!.Name);
        var reinstalled = await installer.ReinstallAsync(default);
        Assert.Equal(declared - 1, reinstalled.Updated);
        Assert.Contains(reinstalled.Notes, note => note.Contains("'AppBlocks: Forms container'") && note.Contains("keeps its own version"));
        Assert.Equal("Site grid", (await dataTypes.GetAsync(FormsContainerGrid))!.Name);
    }

    [Fact]
    public async Task A_reinstall_leaves_a_type_of_the_site_that_took_one_of_the_aliases()
    {
        await using var site = await BlockSite.BootAsync();
        using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var types = services.GetRequiredService<IContentTypeService>();
        await WaitForInstallAsync(types);
        var packaged = types.Get("listOfValues")!;
        Assert.Equal(ContentTypeOperationStatus.Success, await types.DeleteAsync(packaged.Key, Constants.Security.SuperUserKey));
        var own = new ContentType(services.GetRequiredService<IShortStringHelper>(), -1) { Key = Guid.NewGuid(), Alias = "listOfValues", Name = "Site list", AllowedAsRoot = true };
        Assert.True((await types.CreateAsync(own, Constants.Security.SuperUserKey)).Success);

        var change = await services.GetRequiredService<SchemaInstaller>().ReinstallAsync(default);
        Assert.Contains(change.Notes, note => note.Contains("'Site list' (listOfValues)"));
        Assert.Null(types.Get(packaged.Key));
        Assert.Equal(own.Key, types.Get("listOfValues")!.Key);
        Assert.Equal("Site list", types.Get("listOfValues")!.Name);
    }

    [Fact]
    public async Task An_uninstall_refuses_while_content_or_the_site_depend_on_the_definitions_and_otherwise_removes_them_until_a_reinstall()
    {
        await using (var site = await BlockSite.StartAsync())
        {
            using var admin = await site.SignInAsAdministratorAsync();
            using var refused = await admin.PostAsJsonAsync(Api + "/uninstall", new { });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
            var detail = (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString()!;
            Assert.Contains($"({DataSourceSchema.SqlAlias})", detail);
            Assert.Contains($"({BlockSite.PageAlias})", detail);
            var status = await admin.GetFromJsonAsync<JsonElement>(Api);
            Assert.False(status.GetProperty("uninstalled").GetBoolean());
            var packages = status.GetProperty("packages").EnumerateArray().ToArray();
            Assert.Equal(CorePackages, packages.Select(package => package.GetProperty("id").GetString()));
            foreach (var package in packages) Assert.Equal(package.GetProperty("declared").GetInt32(), package.GetProperty("installed").GetInt32());
        }

        await using var bare = await BlockSite.BootAsync();
        using var scope = bare.CreateScope();
        var services = scope.ServiceProvider;
        var types = services.GetRequiredService<IContentTypeService>();
        var dataTypes = services.GetRequiredService<IDataTypeService>();
        var contentFolders = services.GetRequiredService<IContentTypeContainerService>();
        var dataFolders = services.GetRequiredService<IDataTypeContainerService>();
        await WaitForInstallAsync(types);
        var schemas = services.GetServices<PackageDefinitions>().Distinct().ToArray();
        var declared = schemas.Sum(s => s.Definitions("ContentTypes").Concat(s.Definitions("DataTypes")).Count());
        using var administrator = await bare.SignInAsAdministratorAsync();
        var installer = services.GetRequiredService<SchemaInstaller>();
        var change = await installer.UninstallAsync(default);
        Assert.True(change.Deleted > declared, "The folders go too.");
        foreach (var definition in schemas.SelectMany(s => s.Definitions("ContentTypes"))) Assert.Null(types.Get(PackageDefinitions.Key(definition)));
        foreach (var definition in schemas.SelectMany(s => s.Definitions("DataTypes"))) Assert.Null(await dataTypes.GetAsync(PackageDefinitions.Key(definition)));
        Assert.DoesNotContain(await contentFolders.GetAllAsync(), folder => folder.Name == "AppBlocks");
        Assert.DoesNotContain(await dataFolders.GetAllAsync(), folder => folder.Name == "AppBlocks");
        var gone = await administrator.GetFromJsonAsync<JsonElement>(Api);
        Assert.True(gone.GetProperty("uninstalled").GetBoolean());
        Assert.All(gone.GetProperty("packages").EnumerateArray(), package => Assert.Equal(0, package.GetProperty("installed").GetInt32()));

        // A start installs nothing now.
        await installer.EnsureAsync(default);
        Assert.Null(types.Get(DataSourceSchema.SqlAlias));

        using var back = await administrator.PostAsJsonAsync(Api + "/reinstall", new { });
        Assert.Equal(HttpStatusCode.OK, back.StatusCode);
        Assert.Equal(declared, (await back.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("created").GetInt32());
        foreach (var definition in schemas.SelectMany(s => s.Definitions("ContentTypes"))) Assert.NotNull(types.Get(PackageDefinitions.Key(definition)));
        foreach (var definition in schemas.SelectMany(s => s.Definitions("DataTypes"))) Assert.NotNull(await dataTypes.GetAsync(PackageDefinitions.Key(definition)));
        var again = await administrator.GetFromJsonAsync<JsonElement>(Api);
        Assert.False(again.GetProperty("uninstalled").GetBoolean());
        Assert.Equal(declared, again.GetProperty("packages").EnumerateArray().Sum(package => package.GetProperty("installed").GetInt32()));
    }

    [Fact]
    public async Task A_registered_element_is_allowed_in_the_named_Block_Grid_once_both_are_there()
    {
        await using var site = await BlockSite.BootAsync(configure: builder => {
            var appBlocks = (AurorisNet.AppBlocks.AppBlocksBuilder)builder.Services.Single(d => d.ServiceType == typeof(AurorisNet.AppBlocks.AppBlocksBuilder)).ImplementationInstance!;
            appBlocks.AllowInBlockGrid("Site grid", "siteNotice", columnSpan: 6).AllowInBlockGrid("No such grid", "siteNotice");
            using var banner = JsonDocument.Parse("""{"label":"Banner","areaGridColumns":8}""");
            builder.Services.AddSingleton(new BlockGridAllowance("Site grid", "siteBanner", Area: "main")
            {
                GridConfiguration = banner.RootElement,
            });
        });
        using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        await WaitForInstallAsync(services.GetRequiredService<IContentTypeService>());
        var types = services.GetRequiredService<IContentTypeService>();
        var dataTypes = services.GetRequiredService<IDataTypeService>();
        var serializer = services.GetRequiredService<IConfigurationEditorJsonSerializer>();
        var strings = services.GetRequiredService<IShortStringHelper>();
        async Task<IContentType> Element(string alias)
        {
            var element = new ContentType(strings, -1) { Key = Guid.NewGuid(), Alias = alias, Name = alias, IsElement = true };
            Assert.True((await types.CreateAsync(element, Constants.Security.SuperUserKey)).Success);
            return element;
        }

        // The site's grid: a section block whose area "main" takes only the blocks it lists.
        var section = await Element("siteSection");
        var editor = services.GetRequiredService<PropertyEditorCollection>().Single(e => e.Alias == Constants.PropertyEditors.Aliases.BlockGrid);
        var area = $$"""{"key":"{{Guid.NewGuid()}}","alias":"main","columnSpan":12,"rowSpan":1,"specifiedAllowance":[{"elementTypeKey":"{{section.Key}}"}]}""";
        var json = $$"""{"gridColumns":12,"blocks":[{"contentElementTypeKey":"{{section.Key}}","allowAtRoot":true,"allowInAreas":false,"areas":[{{area}}]}]}""";
        var grid = new DataType(editor, serializer) { Key = Guid.NewGuid(), Name = "Site grid", EditorUiAlias = "Umb.PropertyEditorUi.BlockGrid",
            ConfigurationData = editor.GetConfigurationEditor().FromDatabase(json, serializer) };
        Assert.True((await dataTypes.CreateAsync(grid, Constants.Security.SuperUserKey)).Success);
        System.Text.Json.Nodes.JsonObject Configuration() => System.Text.Json.Nodes.JsonNode.Parse(
            editor.GetConfigurationEditor().ToDatabase(dataTypes.GetAsync(grid.Key).GetAwaiter().GetResult()!.ConfigurationData, serializer))!.AsObject();
        System.Text.Json.Nodes.JsonNode[] Blocks(Guid key) => Configuration()["blocks"]!.AsArray()
            .Where(block => string.Equals(block!["contentElementTypeKey"]!.GetValue<string>(), key.ToString(), StringComparison.OrdinalIgnoreCase)).ToArray()!;

        // An element type created after startup, as a package's own startup creates one, is allowed when it is saved.
        var notice = await Element("siteNotice");
        var allowed = Assert.Single(Blocks(notice.Key));
        Assert.True(allowed["allowAtRoot"]!.GetValue<bool>());
        Assert.Equal(6, allowed["columnSpanOptions"]![0]!["columnSpan"]!.GetValue<int>());
        // One for an area goes into the area's list, and not at the root.
        var banner = await Element("siteBanner");
        var bannerConfig = Assert.Single(Blocks(banner.Key));
        Assert.False(bannerConfig["allowAtRoot"]!.GetValue<bool>());
        Assert.Equal("Banner", bannerConfig["label"]!.GetValue<string>());
        Assert.Equal(8, bannerConfig["areaGridColumns"]!.GetValue<int>());
        Assert.Null(bannerConfig["rowMaxSpan"]);
        var listed = Configuration()["blocks"]![0]!["areas"]![0]!["specifiedAllowance"]!.AsArray();
        Assert.Single(listed, entry => string.Equals(entry!["elementTypeKey"]!.GetValue<string>(), banner.Key.ToString(), StringComparison.OrdinalIgnoreCase));

        // Reapplying the registered allowances preserves the site's label and keeps each entry unique.
        var configuration = Configuration();
        configuration["blocks"]!.AsArray().Single(block => string.Equals(block!["contentElementTypeKey"]!.GetValue<string>(), notice.Key.ToString(), StringComparison.OrdinalIgnoreCase))!["label"] = "Site's own label";
        var changed = (await dataTypes.GetAsync(grid.Key))!;
        changed.ConfigurationData = editor.GetConfigurationEditor().FromDatabase(configuration.ToJsonString(), serializer);
        Assert.True((await dataTypes.UpdateAsync(changed, Constants.Security.SuperUserKey)).Success);
        await ActivatorUtilities.CreateInstance<BlockGridAllowances>(services).ApplyAsync(default);
        Assert.Equal("Site's own label", Assert.Single(Blocks(notice.Key))["label"]!.GetValue<string>());
        Assert.Single(Blocks(banner.Key));
        Assert.Equal(3, Configuration()["blocks"]!.AsArray().Count);
        Assert.Equal(2, Configuration()["blocks"]![0]!["areas"]![0]!["specifiedAllowance"]!.AsArray().Count);

        // Key registrations still find a renamed grid. A missing group leaves the block and its settings usable.
        changed = (await dataTypes.GetAsync(grid.Key))!;
        changed.Name = "Renamed site grid";
        Assert.True((await dataTypes.UpdateAsync(changed, Constants.Security.SuperUserKey)).Success);
        var settings = await Element("siteSettings");
        var ungrouped = await Element("siteUngrouped");
        var missingGrid = Guid.NewGuid();
        var builder = services.GetRequiredService<AppBlocksBuilder>();
        builder.AllowInBlockGrid(grid.Key, ungrouped.Alias, "Absent group", settingsElementTypeAlias: settings.Alias)
            .AllowInBlockGrid(grid.Key, notice.Alias, "Absent group", settingsElementTypeAlias: settings.Alias)
            .AllowInBlockGrid(grid.Key, banner.Alias)
            .AllowInBlockGrid(grid.Key, "missingElement")
            .AllowInBlockGrid(grid.Key, section.Alias, settingsElementTypeAlias: "missingSettings")
            .AllowInBlockGrid(missingGrid, notice.Alias).AllowInBlockGrid(missingGrid, banner.Alias)
            .AllowInBlockGrid("Missing by name", notice.Alias);
        var log = new CapturedLog();
        using var loggers = LoggerFactory.Create(logging => logging.AddProvider(log));
        var allowances = ActivatorUtilities.CreateInstance<BlockGridAllowances>(services, loggers.CreateLogger<BlockGridAllowances>());
        await allowances.ApplyAsync(default);
        Assert.DoesNotContain(log.Entries, entry => entry.Level == LogLevel.Warning);
        await allowances.HandleAsync((Umbraco.Cms.Core.Notifications.UmbracoApplicationStartedNotification)null!, default);
        var warnings = log.Entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message).ToArray();
        Assert.Equal(10, warnings.Length);
        // The two earlier name-based registrations for Site grid no longer match after its rename.
        Assert.Equal(2, warnings.Count(message => message.Contains("named Site grid")));
        Assert.Single(warnings, message => message.Contains("named No such grid"));
        Assert.Equal(2, warnings.Count(message => message.Contains($"with key {missingGrid}")));
        Assert.Single(warnings, message => message.Contains("named Missing by name"));
        Assert.Single(warnings, message => message.Contains("missingElement"));
        Assert.Single(warnings, message => message.Contains("missingSettings"));
        Assert.Equal(2, warnings.Count(message => message.Contains("Absent group")));
        Assert.Equal(settings.Key, Guid.Parse(Assert.Single(Blocks(notice.Key))["settingsElementTypeKey"]!.GetValue<string>()));
        var blockWithoutGroup = Assert.Single(Blocks(ungrouped.Key));
        Assert.Equal(settings.Key, Guid.Parse(blockWithoutGroup["settingsElementTypeKey"]!.GetValue<string>()));
        Assert.Null(blockWithoutGroup["groupKey"]);
    }

    private static async Task WaitForInstallAsync(IContentTypeService types)
    {
        for (var i = 0; i < 100 && types.Get(DataSourceSchema.SqlAlias) is null; i++) await Task.Delay(100);
        Assert.NotNull(types.Get(DataSourceSchema.SqlAlias));
    }

}
