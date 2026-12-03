using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Cache;
using Umbraco.Cms.Core.Configuration.Models;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Entities;
using Umbraco.Cms.Core.Packaging;
using Umbraco.Cms.Core.PropertyEditors;
using Umbraco.Cms.Core.Scoping;
using Umbraco.Cms.Core.Serialization;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Services.OperationStatus;

namespace AurorisNet.AppBlocks.Setup;

/// <summary>
/// Installs missing package definitions from the current schema for a fresh site, and on request resets every definition to
/// the schema or removes them all. Automatic installation respects Umbraco’s package schema setting.
/// </summary>
/// <remarks>
/// Each definition the installer creates or resets is recorded in Umbraco's key-value table, under <c>AppBlocks:Definition:&lt;key&gt;</c>,
/// as the SHA-256 of the definition the build had. A later build whose definition differs from the record has changed it: a start
/// says so and leaves the site's definition alone, or resets it when <see cref="UpdateSetting"/> is true.
/// </remarks>
public sealed partial class SchemaInstaller(IContentTypeService contentTypes, IDataTypeService dataTypes,
    IContentTypeContainerService contentFolders, IDataTypeContainerService dataFolders,
    PropertyEditorCollection editors, IConfigurationEditorJsonSerializer serializer, IPackagingService packaging,
    ICoreScopeProvider scopes, ILogger<SchemaInstaller> logger, IEnumerable<PackageDefinitions> schemas,
    SchemaProperties properties, IOptions<PackageMigrationSettings> migrationSettings, AppCaches caches, IIdKeyMap keys, IKeyValueService keyValues,
    IMediaTypeService mediaTypes, IMemberTypeService memberTypes,
    SchemaUsage usage, IConfiguration configuration, DefinitionRegistry registrations, BlockGridAllowances allowances)
{
    /// <summary>The setting that has a start reset each definition whose record differs from this build's. It is false unless the site sets it.</summary>
    public const string UpdateSetting = "AppBlocks:Definitions:UpdateAtStartup";

    /// <summary>The prefix of the key-value entries that record each definition as the installer last wrote it on this site.</summary>
    public const string RecordPrefix = "AppBlocks:Definition:";

    /// <summary>The key-value entry that records one definition.</summary>
    public static string RecordKey(Guid definition) => RecordPrefix + definition.ToString("D");

    /// <summary>The SHA-256 of a definition as its package has it, whatever the indentation and line endings of its file.</summary>
    public static string Fingerprint(XElement definition)
    {
        var text = new StringBuilder();
        // Line breaks inside a value are written as they were read, so the same file gives the same fingerprint on every platform.
        using (var writer = System.Xml.XmlWriter.Create(text, new System.Xml.XmlWriterSettings { OmitXmlDeclaration = true, NewLineHandling = System.Xml.NewLineHandling.None }))
            definition.WriteTo(writer);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>The key-value entry that <see cref="UninstallAsync"/> sets, so that no start installs the definitions again until <see cref="ReinstallAsync"/>.</summary>
    public const string UninstalledKey = "AppBlocks.Definitions.Uninstalled";

    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Whether <see cref="UninstallAsync"/> removed the definitions and nothing has installed them since.</summary>
    public bool Uninstalled => keyValues.GetValue(UninstalledKey) == "true";

    /// <summary>
    /// Installs what is missing, and logs which installed definitions this build has changed since. When <see cref="UpdateSetting"/>
    /// is true it resets those as <see cref="UpdateAsync"/> does. After an uninstall it does nothing, and says so, until a reinstall.
    /// </summary>
    public async Task EnsureAsync(CancellationToken ct)
    {
        if (!migrationSettings.Value.RunSchemaAndContentMigrations) return;
        if (Uninstalled)
        {
            logger.LogInformation("The AppBlocks definitions were uninstalled from this site. Nothing installs until they are reinstalled from Settings > AppBlocks > Definitions.");
            return;
        }
        var mode = configuration.GetValue<bool>(UpdateSetting) ? Reset.Changed : Reset.None;
        await RunAsync(() => InstallAsync(mode, ct), ct);
    }

    /// <summary>
    /// Installs what is missing and resets each installed definition whose record differs from this build's: one the build changed
    /// since the installer last wrote it here, and one installed before records were kept. A definition whose record matches stays
    /// as the site has it, with any change an administrator made to it. After an uninstall it does nothing, and says so in a note.
    /// </summary>
    public async Task<SchemaChange> UpdateAsync(CancellationToken ct)
    {
        if (Uninstalled) return new SchemaChange(0, 0, 0, ["The definitions were uninstalled from this site, so nothing was updated."]);
        return await RunAsync(() => InstallAsync(Reset.Changed, ct), ct);
    }

    /// <summary>
    /// Resets every definition to the schema, in place and by key, and installs what is missing: names, properties, allowed children,
    /// data type settings and folders. Content of these types keeps its values, except those of a property the schema no longer has,
    /// and a site's own type that took one of the aliases is left alone. So is a definition the site registered as its own
    /// (<c>SiteOwnsDefinition</c>), which a note names. All of it in one transaction, like an install.
    /// </summary>
    public async Task<SchemaChange> ReinstallAsync(CancellationToken ct)
    {
        var change = await RunAsync(() => InstallAsync(Reset.All, ct), ct);
        logger.LogInformation("Reinstalled the AppBlocks definitions: {Created} created, {Updated} reset. {Notes}", change.Created, change.Updated, string.Join(" ", change.Notes));
        return change;
    }

    /// <summary>
    /// Removes every definition of the schema from Umbraco, and the AppBlocks folders they leave empty, then keeps startup from
    /// installing them again. It refuses, changing nothing, while content of these types exists or a type of the site's own uses one
    /// of these data types, because deleting those would delete that content: the <see cref="SchemaInUseException"/> names each one.
    /// </summary>
    public async Task<SchemaChange> UninstallAsync(CancellationToken ct)
    {
        var change = await RunAsync(() => RemoveAsync(ct), ct);
        logger.LogWarning("Uninstalled the AppBlocks definitions: {Deleted} deleted. Nothing installs on startup until they are reinstalled.", change.Deleted);
        return change;
    }

    /// <summary>Each package's installed definitions. Looking changes nothing.</summary>
    public async Task<DefinitionsStatus> StatusAsync(CancellationToken ct)
    {
        var packages = new List<DefinitionsPackage>();
        var recorded = Recorded();
        foreach (var schema in schemas.DistinctBy(s => s.Assembly))
        {
            ct.ThrowIfCancellationRequested();
            var name = schema.Assembly.GetName().Name!;
            var declared = 0;
            var installed = 0;
            var unrecorded = 0;
            var changed = new List<string>();
            void Count(XElement definition, bool present)
            {
                declared++;
                if (!present) return;
                installed++;
                // A definition the site keeps its own version of is the site's to compare.
                if (registrations.SiteOwnedDefinitions.Contains(Key(definition))) return;
                var stored = recorded.GetValueOrDefault(RecordKey(Key(definition)));
                if (stored is null) unrecorded++;
                else if (stored != Fingerprint(definition)) changed.Add(Name(definition));
            }
            foreach (var definition in schema.Definitions("ContentTypes")) Count(definition, contentTypes.Get(Key(definition)) is not null);
            foreach (var definition in schema.Definitions("DataTypes")) Count(definition, await dataTypes.GetAsync(Key(definition)) is not null);
            packages.Add(new DefinitionsPackage(name, name, Version(schema.Assembly), declared, installed, changed, unrecorded));
        }
        return new DefinitionsStatus(Uninstalled, packages);
    }

    private async Task<SchemaChange> RunAsync(Func<Task<SchemaChange>> action, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try { return await action(); }
        catch
        {
            // A rollback undoes the database, not Umbraco's caches, which took in each definition as it was written. Left there, a retry
            // in this process sees data types that do not exist, skips them, and fails on a foreign key instead of installing them.
            caches.IsolatedCaches.ClearAllCaches();
            caches.RuntimeCache.Clear();
            keys.ClearCache();
            throw;
        }
        finally { Gate.Release(); }
    }

    /// <summary>Which of the definitions a site already has an install resets to the schema.</summary>
    private enum Reset
    {
        /// <summary>None of them: a start that installs what is missing.</summary>
        None,
        /// <summary>Those whose record differs from this build's definition, and those with no record.</summary>
        Changed,
        /// <summary>Every one: a reinstall.</summary>
        All,
    }

    /// <summary>What the installer last wrote of each definition on this site, by <see cref="RecordKey"/>.</summary>
    private IReadOnlyDictionary<string, string?> Recorded() => keyValues.FindByKeyPrefix(RecordPrefix) ?? new Dictionary<string, string?>();

    private async Task<SchemaChange> InstallAsync(Reset mode, CancellationToken ct)
    {
        // Roll back folders and definitions together, so a retry cannot mistake a partial type for a customization.
        using var scope = scopes.CreateCoreScope();
        // Acquire the writer before inspecting definitions. A concurrent login can otherwise invalidate SQLite's read snapshot.
        scope.EagerWriteLock(Constants.Locks.KeyValues);
        var recorded = Recorded();
        var change = new Change();
        var created = await ImportMissingAsync(change, ct);
        var records = new Dictionary<Guid, string>();
        var behind = new List<string>();
        var unrecorded = 0;
        // Whether to reset a definition the site has. One created or reset now is recorded as this build has it. One left alone is
        // counted when the build has changed it since, or when nothing recorded it.
        bool Resets(XElement definition)
        {
            var key = Key(definition);
            var fingerprint = Fingerprint(definition);
            var stored = recorded.GetValueOrDefault(RecordKey(key));
            var isNew = created.Contains(key);
            // A definition the site keeps its own version of is installed when missing and never reset.
            var sites = registrations.SiteOwnedDefinitions.Contains(key);
            var resets = !isNew && !sites && (mode == Reset.All || mode == Reset.Changed && stored != fingerprint);
            if ((isNew || resets) && stored != fingerprint) records[key] = fingerprint;
            if (resets && mode == Reset.Changed) change.Notes.Add($"Updated '{Name(definition)}' to this build's definition.");
            if (sites && !isNew && mode == Reset.All) change.Notes.Add($"Left '{Name(definition)}' as it is, because the site keeps its own version of it.");
            if (!isNew && !resets && !sites && stored is null) unrecorded++;
            if (!isNew && !resets && !sites && stored is not null && stored != fingerprint) behind.Add(Name(definition));
            return resets;
        }
        var installedGrids = new Dictionary<Guid, string>();
        foreach (var definition in Definitions("DataTypes"))
        {
            ct.ThrowIfCancellationRequested();
            var key = Key(definition);
            var existing = await dataTypes.GetAsync(key);
            if (existing is null) continue;
            var reset = Resets(definition);
            if (reset)
            {
                var (info, editor, storage, configuration) = Editor(definition, editors, serializer);
                var folder = await FolderAsync(dataFolders, Value(info, "Folder"));
                existing.Name = Value(info, "Name");
                existing.Editor = editor;
                existing.EditorUiAlias = Value(info, "EditorUIAlias");
                existing.DatabaseType = storage;
                existing.ConfigurationData = configuration;
                if (existing.ParentId != folder) existing.ParentId = folder;
                var result = await dataTypes.UpdateAsync(existing, Constants.Security.SuperUserKey);
                if (!result.Success) throw new InvalidOperationException($"AppBlocks could not reset data type '{existing.Name}' ({key}): {result.Status}.");
                change.Updated++;
            }
            if ((reset || created.Contains(key)) && existing.EditorAlias is (Constants.PropertyEditors.Aliases.BlockGrid or Constants.PropertyEditors.Aliases.BlockList))
                installedGrids.Add(key, existing.Name!);
        }

        var touched = new List<(XElement Definition, IContentType Type, bool Reset)>();
        foreach (var definition in Definitions("ContentTypes"))
        {
            ct.ThrowIfCancellationRequested();
            var key = Key(definition);
            var alias = definition.Attribute("Alias")!.Value;
            var existing = contentTypes.Get(key);
            if (existing is null)
            {
                if (contentTypes.Get(alias) is { } taken)
                {
                    // The site's, by its key, and left alone whatever the schema says, so the package's type goes uninstalled.
                    if (mode == Reset.All) change.Notes.Add($"Left the site's own '{taken.Name}' ({alias}) alone, so the package's {alias} is not installed.");
                    continue;
                }
                throw new InvalidOperationException($"The package importer did not install content type '{alias}' ({key}).");
            }
            var resets = Resets(definition);
            if (created.Contains(key)) { touched.Add((definition, existing, false)); continue; }
            if (!resets)
            {
                // Earlier installs passed uSync's empty-GUID sentinel straight to Umbraco's package importer, leaving
                // ListView = Guid.Empty instead of null and breaking backoffice workspaces with a 404 on data-type/00000000-....
                if (existing.ListView == Guid.Empty)
                {
                    existing.ListView = null;
                    var repaired = await contentTypes.UpdateAsync(existing, Constants.Security.SuperUserKey);
                    if (!repaired.Success) throw new InvalidOperationException($"AppBlocks could not repair content type '{alias}' ({key}): {repaired.Result}.");
                }
                continue;
            }
            await ResetAsync(existing, definition, change);
            var reset = await contentTypes.UpdateAsync(existing, Constants.Security.SuperUserKey);
            if (!reset.Success) throw new InvalidOperationException($"AppBlocks could not reset content type '{alias}' ({key}): {reset.Result}.");
            touched.Add((definition, existing, true));
            change.Updated++;
        }

        // All referenced types now exist. Only types created or reset in this transaction may be changed.
        foreach (var (definition, type, reset) in touched)
        {
            ct.ThrowIfCancellationRequested();
            var children = definition.Element("Structure")!.Elements("ContentType").ToArray();
            if (children.Length == 0 && !reset) continue;
            var allowed = new List<ContentTypeSort>();
            foreach (var child in children.OrderBy(child => (int)child.Attribute("SortOrder")!))
            {
                var key = Guid.Parse(child.Attribute("Key")!.Value);
                var target = contentTypes.Get(key) ?? contentTypes.Get(child.Value.Trim());
                // A fresh site can install the base package without its optional companions.
                if (target is null && (bool?)child.Attribute("Optional") == true) continue;
                if (target is null) throw new InvalidOperationException($"AppBlocks content type '{type.Alias}' requires missing child type '{child.Value}'.");
                allowed.Add(new ContentTypeSort(target.Key, allowed.Count, target.Alias));
            }
            type.AllowedContentTypes = allowed;
            var result = await contentTypes.UpdateAsync(type, Constants.Security.SuperUserKey);
            if (!result.Success) throw new InvalidOperationException($"AppBlocks could not install child types for '{type.Alias}': {result.Result}.");
        }

        ct.ThrowIfCancellationRequested();
        if (installedGrids.Count > 0) await allowances.RestoreAsync(installedGrids, ct);
        foreach (var (key, fingerprint) in records) keyValues.SetValue(RecordKey(key), fingerprint);
        if (mode == Reset.All) keyValues.SetValue(UninstalledKey, "false");
        scope.Complete();
        if (change.Created > 0 && mode != Reset.All) logger.LogInformation("Installed {Count} missing AppBlocks definitions.", change.Created);
        if (change.Updated > 0 && mode == Reset.Changed)
            logger.LogInformation("Updated {Count} AppBlocks definitions to this build's. {Notes}", change.Updated, string.Join(" ", change.Notes));
        if (behind.Count > 0)
            logger.LogWarning("This build changed {Count} AppBlocks definitions since they were installed on this site, and they stay as installed: {Names}. "
                + "Reinstall them from Settings > AppBlocks > Definitions, or set {Setting} to true so that a start updates them.", behind.Count, string.Join(", ", behind), UpdateSetting);
        if (unrecorded > 0)
            logger.LogInformation("{Count} AppBlocks definitions on this site have no record of the build that installed them, so a build that changes them "
                + "goes unnoticed. A reinstall from Settings > AppBlocks > Definitions records them.", unrecorded);
        return change.Result();
    }

    /// <summary>Makes an existing type the schema's, keeping each property the site's content already has values for, by alias.</summary>
    private async Task ResetAsync(IContentType type, XElement definition, Change change)
    {
        var info = Info(definition);
        var alias = (string)definition.Attribute("Alias")!;
        if (type.Alias != alias)
        {
            if (contentTypes.Get(alias) is { } taken && taken.Key != type.Key)
                change.Notes.Add($"Kept the package type's alias '{type.Alias}' because '{taken.Name}' already uses '{alias}'.");
            else type.Alias = alias;
        }
        type.Name = Value(info, "Name");
        type.Icon = Value(info, "Icon");
        type.Thumbnail = Value(info, "Thumbnail");
        type.Description = Value(info, "Description");
        type.AllowedAsRoot = (bool)info.Element("AllowAtRoot")!;
        type.IsElement = (bool)info.Element("IsElement")!;
        type.AllowedInLibrary = (bool)info.Element("AllowedInLibrary")!;
        type.Variations = Enum.Parse<ContentVariation>(Value(info, "Variations"));
        type.ListView = OptionalGuid(info, "ListView");
        type.HistoryCleanup = Cleanup(info);
        var folder = await FolderAsync(contentFolders, Value(info, "Folder"));
        if (type.ParentId != folder) type.ParentId = folder;

        var tabs = definition.Element("Tabs")!.Elements("Tab").ToArray();
        foreach (var tab in tabs)
        {
            var wanted = SchemaProperties.Group(tab);
            if (type.PropertyGroups.FirstOrDefault(g => g.Alias == wanted.Alias) is { } group)
            {
                group.Key = wanted.Key;
                group.Name = wanted.Name;
                group.Type = wanted.Type;
                group.SortOrder = wanted.SortOrder;
            }
            else type.PropertyGroups.Add(wanted);
        }

        var aliases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in definition.Element("GenericProperties")!.Elements("GenericProperty"))
        {
            var wanted = await properties.PropertyAsync(type.Alias, property);
            aliases.Add(wanted.Alias);
            var tab = (string?)property.Element("Tab")?.Attribute("Alias");
            if (type.PropertyTypes.FirstOrDefault(p => p.Alias == wanted.Alias) is not { } current)
            {
                SchemaProperties.Add(type, wanted, tab);
                continue;
            }
            // The same property, so its values stay with it: only what the schema says about it changes.
            current.Key = wanted.Key;
            current.Name = wanted.Name;
            current.Description = wanted.Description;
            current.SortOrder = wanted.SortOrder;
            current.Mandatory = wanted.Mandatory;
            current.MandatoryMessage = wanted.MandatoryMessage;
            current.ValidationRegExp = wanted.ValidationRegExp;
            current.ValidationRegExpMessage = wanted.ValidationRegExpMessage;
            current.LabelOnTop = wanted.LabelOnTop;
            current.Variations = wanted.Variations;
            current.DataTypeId = wanted.DataTypeId;
            current.DataTypeKey = wanted.DataTypeKey;
            current.PropertyEditorAlias = wanted.PropertyEditorAlias;
            current.ValueStorageType = wanted.ValueStorageType;
            if (!string.IsNullOrEmpty(tab) && type.PropertyGroups.FirstOrDefault(g => g.PropertyTypes?.Contains(wanted.Alias) == true)?.Alias != tab)
                type.MovePropertyType(wanted.Alias, tab);
        }
        foreach (var extra in type.PropertyTypes.Where(p => !aliases.Contains(p.Alias)).Select(p => p.Alias).ToArray())
        {
            type.RemovePropertyType(extra);
            change.Notes.Add($"Removed the property '{extra}' from {type.Alias}, which the package does not have; its values are gone.");
        }
        foreach (var group in type.PropertyGroups.Where(g => !tabs.Any(tab => Value(tab, "Alias") == g.Alias)).Select(g => g.Alias).ToArray())
            type.RemovePropertyGroup(group);
    }

    private async Task<SchemaChange> RemoveAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateCoreScope();
        var change = new Change();
        var declaredTypes = Definitions("ContentTypes").Select(Key).ToHashSet();
        var declaredData = Definitions("DataTypes").Select(Key).ToHashSet();
        var installedTypes = declaredTypes.Select(contentTypes.Get).OfType<IContentType>().ToArray();
        var installedData = new List<IDataType>();
        foreach (var key in declaredData) if (await dataTypes.GetAsync(key) is { } dataType) installedData.Add(dataType);

        // Deleting a type deletes its content, and deleting a data type deletes every property using it along with its values.
        var problems = new List<string>();
        foreach (var type in installedTypes)
            if (contentTypes.HasContentNodes(type.Id)) problems.Add($"Content of the type '{type.Name}' ({type.Alias}) exists. Delete it first, from the recycle bin too.");
        var others = contentTypes.GetAll().Where(t => !declaredTypes.Contains(t.Key)).Cast<IContentTypeComposition>()
            .Concat(mediaTypes.GetAll()).Concat(memberTypes.GetAll());
        foreach (var other in others)
        {
            foreach (var composition in other.ContentTypeComposition.Where(c => declaredTypes.Contains(c.Key)))
                problems.Add($"The site's own type '{other.Name}' uses the composition '{composition.Name}'. Remove that composition first.");
            foreach (var property in other.PropertyTypes.Where(p => declaredData.Contains(p.DataTypeKey)))
                problems.Add($"The site's own type '{other.Name}' ({other.Alias}) uses the data type '{installedData.FirstOrDefault(d => d.Key == property.DataTypeKey)?.Name}' on its property '{property.Alias}'. Remove that property first.");
        }
        foreach (var dataType in (await dataTypes.GetAllAsync()).Where(d => !declaredData.Contains(d.Key)))
        {
            IEnumerable<IBlockConfiguration> blocks = dataType.ConfigurationObject switch
            {
                BlockGridConfiguration grid => grid.Blocks ?? [],
                BlockListConfiguration list => list.Blocks ?? [],
                SingleBlockConfiguration single => single.Blocks ?? [],
                RichTextConfiguration richText => richText.Blocks ?? [],
                _ => []
            };
            foreach (var key in blocks.SelectMany(b => new[] { b.ContentElementTypeKey, b.SettingsElementTypeKey ?? Guid.Empty }).Distinct().Where(declaredTypes.Contains))
                problems.Add($"The site's data type '{dataType.Name}' allows the AppBlocks element '{contentTypes.Get(key)?.Name}'. Remove that block or settings type from the data type first.");
        }
        // Saved blocks can outlive a data type's allowed-block configuration.
        problems.AddRange(usage.Find(declaredTypes, ct));
        if (problems.Count > 0) throw new SchemaInUseException(problems);

        foreach (var type in installedTypes)
        {
            ct.ThrowIfCancellationRequested();
            var status = await contentTypes.DeleteAsync(type.Key, Constants.Security.SuperUserKey);
            if (status != ContentTypeOperationStatus.Success) throw new InvalidOperationException($"AppBlocks could not delete content type '{type.Alias}': {status}.");
            change.Deleted++;
        }
        foreach (var dataType in installedData)
        {
            ct.ThrowIfCancellationRequested();
            var result = await dataTypes.DeleteAsync(dataType.Key, Constants.Security.SuperUserKey);
            if (!result.Success) throw new InvalidOperationException($"AppBlocks could not delete data type '{dataType.Name}': {result.Status}.");
            change.Deleted++;
        }
        // The folders the schema names, deepest first, when nothing is left in them; one a site filled stays.
        var remainingData = (await dataTypes.GetAllAsync()).Select(t => t.ParentId).ToHashSet();
        await RemoveFoldersAsync(contentFolders, Definitions("ContentTypes"), id => contentTypes.GetAll().Any(t => t.ParentId == id), change);
        await RemoveFoldersAsync(dataFolders, Definitions("DataTypes"), remainingData.Contains, change);
        keyValues.SetValue(UninstalledKey, "true");
        scope.Complete();
        return change.Result();
    }

    private static async Task RemoveFoldersAsync<T>(IEntityTypeContainerService<T> folders, IEnumerable<XElement> definitions, Func<int, bool> hasTypes, Change change) where T : ITreeEntity
    {
        var paths = definitions.Select(d => Value(d.Element("Info")!, "Folder")).Distinct().OrderByDescending(path => path.Count(c => c == '/')).ToArray();
        foreach (var path in paths)
        {
            var folder = await FindFolderAsync(folders, path);
            if (folder is null || hasTypes(folder.Id) || (await folders.GetAllAsync()).Any(f => f.ParentId == folder.Id)) continue;
            var result = await folders.DeleteAsync(folder.Key, Constants.Security.SuperUserKey);
            if (result.Success) change.Deleted++;
        }
    }

    private IEnumerable<XElement> Definitions(string kind) => schemas.DistinctBy(s => s.Assembly).SelectMany(schema => schema.Definitions(kind));

    /// <summary>A data type definition's editor, and its storage and settings as that editor keeps them.</summary>
    private static (XElement Info, IDataEditor Editor, ValueStorageType Storage, IDictionary<string, object> Configuration) Editor(XElement definition,
        PropertyEditorCollection editors, IConfigurationEditorJsonSerializer serializer)
    {
        var info = definition.Element("Info")!;
        var editorAlias = Value(info, "EditorAlias");
        var editor = editors.FirstOrDefault(e => e.Alias == editorAlias)
            ?? throw new InvalidOperationException($"AppBlocks data type '{Value(info, "Name")}' requires missing editor '{editorAlias}'.");
        // Stored as the editor stores it, as a site's own data types are; the type's default is long text whatever the editor.
        return (info, editor, ValueTypes.ToStorageType(editor.GetValueEditor().ValueType), editor.GetConfigurationEditor().FromDatabase(Value(definition, "Config"), serializer));
    }

    // The embedded files also serve uSync hosts. Adapt that format at this boundary, letting Umbraco own initial creation.
    // Only missing definitions are passed: the native importer otherwise merges existing types and moves existing data types.
    private async Task<HashSet<Guid>> ImportMissingAsync(Change change, CancellationToken ct)
    {
        var created = new HashSet<Guid>();
        var data = new XElement("DataTypes");
        foreach (var definition in Definitions("DataTypes"))
        {
            ct.ThrowIfCancellationRequested();
            if (await dataTypes.GetAsync(Key(definition)) is not null) continue;
            var (info, editor, storage, _) = Editor(definition, editors, serializer);
            data.Add(new XElement("DataType", new XAttribute("Definition", Key(definition)), new XAttribute("Name", Value(info, "Name")),
                new XAttribute("Id", editor.Alias), new XAttribute("EditorUiAlias", Value(info, "EditorUIAlias")),
                new XAttribute("DatabaseType", storage), new XAttribute("Folders", Value(info, "Folder")),
                new XAttribute("Configuration", Value(definition, "Config"))));
            created.Add(Key(definition));
        }
        var types = new XElement("DocumentTypes");
        foreach (var definition in Definitions("ContentTypes"))
        {
            ct.ThrowIfCancellationRequested();
            if (contentTypes.Get(Key(definition)) is not null || contentTypes.Get(definition.Attribute("Alias")!.Value) is not null) continue;
            var native = new XElement(definition);
            native.Name = "DocumentType";
            var info = Info(native);
            if (OptionalGuid(info, "ListView") is null) info.Element("ListView")?.Remove();
            info.Add(new XElement("Key", Key(definition)), new XElement("Alias", definition.Attribute("Alias")!.Value));
            native.SetAttributeValue("Folders", Value(info, "Folder"));
            foreach (var property in native.Element("GenericProperties")!.Elements("GenericProperty"))
                if (await dataTypes.GetAsync(Guid.Parse(Value(property, "Definition"))) is { } existingData)
                    // Preserve a host's editor customization on this exact data type instead of the importer's alias fallback.
                    property.SetElementValue("Type", existingData.EditorAlias);
            // Structure is applied after all packages' types exist, retaining the optional companion references.
            native.Element("Structure")!.RemoveNodes();
            types.Add(native);
            created.Add(Key(definition));
        }
        if (created.Count == 0) return created;
        packaging.InstallCompiledPackageData(new XDocument(new XElement("umbPackage",
            new XElement("info", new XElement("package", new XElement("name", "AppBlocks"))), data, types)));
        // Cancelable Umbraco notifications can refuse individual saves. Roll back the import if any definition is missing.
        foreach (var definition in data.Elements())
            if (await dataTypes.GetAsync(Guid.Parse(definition.Attribute("Definition")!.Value)) is null)
                throw new InvalidOperationException($"The package importer did not install data type '{definition.Attribute("Name")!.Value}'.");
        foreach (var definition in types.Elements())
            if (contentTypes.Get(Key(definition)) is null)
                throw new InvalidOperationException($"The package importer did not install content type '{definition.Attribute("Alias")!.Value}'.");
        change.Created += created.Count;
        return created;
    }

    /// <summary>The definition's Info, checked: the package catalogue contains standalone types and no site templates or compositions.</summary>
    private static XElement Info(XElement definition)
    {
        var info = definition.Element("Info")!;
        // Reject unsupported definitions instead of silently installing an incomplete type.
        if (info.Element("Compositions")!.HasElements || info.Element("AllowedTemplates")!.HasElements || Value(info, "DefaultTemplate").Length > 0)
            throw new InvalidOperationException($"AppBlocks schema '{definition.Attribute("Alias")!.Value}' must not declare site templates or compositions.");
        return info;
    }

    private static Umbraco.Cms.Core.Models.ContentEditing.HistoryCleanup Cleanup(XElement info)
        => info.Element("HistoryCleanup") is { } cleanup
            ? new Umbraco.Cms.Core.Models.ContentEditing.HistoryCleanup
            {
                PreventCleanup = (bool)cleanup.Element("PreventCleanup")!,
                KeepAllVersionsNewerThanDays = OptionalInt(cleanup, "KeepAllVersionsNewerThanDays"),
                KeepLatestVersionPerDayForDays = OptionalInt(cleanup, "KeepLatestVersionPerDayForDays"),
            }
            : new Umbraco.Cms.Core.Models.ContentEditing.HistoryCleanup();

    private static async Task<int> FolderAsync<T>(IEntityTypeContainerService<T> folders, string path) where T : ITreeEntity
    {
        EntityContainer? parent = null;
        var level = 1;
        foreach (var segment in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var name = WebUtility.UrlDecode(segment);
            var folder = (await folders.GetAsync(name, level++)).FirstOrDefault(f => f.ParentId == (parent?.Id ?? -1));
            if (folder is null)
            {
                var result = await folders.CreateAsync(null, name, parent?.Key, Constants.Security.SuperUserKey);
                if (!result.Success || result.Result is null)
                    throw new InvalidOperationException($"AppBlocks could not create schema folder '{path}': {result.Status}.");
                folder = result.Result;
            }
            parent = folder;
        }
        return parent?.Id ?? -1;
    }

    private static async Task<EntityContainer?> FindFolderAsync<T>(IEntityTypeContainerService<T> folders, string path) where T : ITreeEntity
    {
        EntityContainer? parent = null;
        var level = 1;
        foreach (var segment in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var name = WebUtility.UrlDecode(segment);
            parent = (await folders.GetAsync(name, level++)).FirstOrDefault(f => f.ParentId == (parent?.Id ?? -1));
            if (parent is null) return null;
        }
        return parent;
    }

    private static string Version(Assembly assembly)
        => (assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? assembly.GetName().Version?.ToString() ?? "").Split('+')[0];

    private static Guid Key(XElement definition) => Guid.Parse(definition.Attribute("Key")!.Value);
    private static string Name(XElement definition) => Value(definition.Element("Info")!, "Name");
    private static string Value(XElement element, string name) => SchemaProperties.Value(element, name);
    private static Guid? OptionalGuid(XElement element, string name) => Guid.TryParse(Value(element, name), out var value) && value != Guid.Empty ? value : null;
    private static int? OptionalInt(XElement element, string name) => Value(element, name) is { Length: > 0 } value ? int.Parse(value) : null;

    private sealed class Change
    {
        public int Created;
        public int Updated;
        public int Deleted;
        public List<string> Notes { get; } = [];
        public SchemaChange Result() => new(Created, Updated, Deleted, Notes);
    }
}
