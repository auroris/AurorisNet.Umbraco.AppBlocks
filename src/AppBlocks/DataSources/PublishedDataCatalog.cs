using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Services.Navigation;
using Umbraco.Cms.Core.Web;

namespace AurorisNet.AppBlocks.DataSources;

public sealed record ListOfValuesDefinition(Guid Key, string Alias, string Name, DataSourceDefinition DataSource,
    string DisplayColumn, string ValueColumn, int MaximumRows = 1000);

/// <summary>
/// Published data sources and lists of values shared by forms and companion packages. Loading finds the published lists and their
/// aliases; a list's definition, and the plan of the source it reads, is read when a lookup first needs it, so a request that uses one
/// list does not read the schema of every list's source. Enumerating <see cref="Lists"/> reads them all.
/// </summary>
public sealed class PublishedDataCatalog(IUmbracoContextFactory contexts, IDocumentNavigationQueryService navigation,
    DataSourceCatalog sources, DataSourceRuntime runtime, PublishedDefinitionWarnings warnings,
    ILogger<PublishedDataCatalog> logger, AurorisNet.AppBlocks.Connections.ConnectionCatalog? managed = null)
{
    public const string ListAlias = AurorisNet.AppBlocks.Blocks.AppBlocksAliases.ListOfValues;
    private PublishedListIndex? lists;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DataSourceRuntime.PlanEntry> plans = new(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, ListOfValuesDefinition> Lists => lists ?? throw new NotLoadedException(typeof(PublishedDataCatalog));
    private Task? loading;

    /// <summary>Finds the published lists once per scope; a load that failed is thrown to its callers and tried again by the next one.</summary>
    public Task LoadAsync()
    {
        if (loading is { IsFaulted: true } or { IsCanceled: true }) loading = null;
        return loading ??= LoadCoreAsync();
    }

    public ListOfValuesDefinition? FindList(string? selection)
    {
        if (string.IsNullOrWhiteSpace(selection)) return null;
        var loaded = lists ?? throw new NotLoadedException(typeof(PublishedDataCatalog));
        return AurorisNet.AppBlocks.Blocks.AppBlockValues.DocumentKey(selection) is { } key
            ? loaded.FindByKey(key) : loaded.GetValueOrDefault(selection);
    }

    public DataSourceDefinition? ResolveSource(string selection) => AurorisNet.AppBlocks.Blocks.AppBlockValues.DocumentKey(selection) is { } key
        ? sources.FindByKey(key)?.Definition
        : sources.DataSources.FirstOrDefault(source => source.Alias == selection)?.Definition;

    public ListOfValuesDefinition? ReadList(Guid key, string name, Func<string, object?> value, ICollection<string> errors)
    {
        var start = errors.Count;
        var alias = Text(value, "alias");
        if (!DataSourceDefinition.IsAlias(alias)) errors.Add("Enter a list alias starting with a letter, using letters, digits, '.', '-' or '_'.");
        var source = ListSource(key, name, value);
        var display = Text(value, "displayColumn"); var stored = Text(value, "valueColumn");
        var maximum = 1000;
        if (Text(value, "maximumRows") is { Length: > 0 } raw && (!int.TryParse(raw, out maximum) || maximum < 1)) errors.Add("Maximum rows must be a positive whole number.");
        if (source is null) errors.Add("Select a published SQL data source.");
        else if (Text(value, "dataSource").Length == 0 && source.Access is not (DataSourceAccess.Public or DataSourceAccess.NotPublic))
            errors.Add("Select Public or Not public access for the inline SQL; Specific groups needs read groups, which a data source names.");
        else if (PlanOf(source).Entry.Plan is not { } plan) errors.Add("The list's data source cannot read its database schema.");
        else if (!plan.CanQuery) errors.Add("A create-only data source cannot supply a list of values.");
        else
        {
            if (!plan.Columns.Any(c => c.Column.Equals(display, StringComparison.OrdinalIgnoreCase))) errors.Add("Select an existing display column.");
            if (!plan.Columns.Any(c => c.Column.Equals(stored, StringComparison.OrdinalIgnoreCase))) errors.Add("Select an existing value column.");
        }
        return errors.Count == start ? new(key, alias, name, source!, display, stored, maximum) : null;
    }

    /// <summary>
    /// The source a list reads: the data source it selects, with its own access, or the list's connection and SQL with the list's access.
    /// An empty connection is the AppBlocks database, as for a data source.
    /// </summary>
    private DataSourceDefinition? ListSource(Guid key, string name, Func<string, object?> value) => Text(value, "dataSource") is { Length: > 0 } selection
        ? ResolveSource(selection)
        : new DataSourceDefinition {
            Key = key, Name = name, Alias = Text(value, "alias"), Source = Text(value, "sql"), Access = InlineAccess(value),
            Connection = Text(value, "connection") is { Length: > 0 } connection ? connection : AurorisNet.AppBlocks.Connections.ConnectionCatalog.ApplicationConnection,
        };

    /// <summary>The inline SQL's access: Public when the list leaves it empty, as every list had before it could choose; null for a value that is not one.</summary>
    private static DataSourceAccess? InlineAccess(Func<string, object?> value)
        => Text(value, "access") is { Length: > 0 } access ? DataSourceDefinition.ReadAccess(access) : DataSourceAccess.Public;


    /// <summary>
    /// What a node reads besides itself, for the definition cache: the data source's published definition and
    /// whether its schema could be read, so republishing, unpublishing or recovering the source reads the node again.
    /// </summary>
    public string SourceVersion(DataSourceDefinition? source)
    {
        if (source is null) return "";
        var (fingerprint, entry) = PlanOf(source);
        return entry.Plan is null ? fingerprint + ":unavailable" : fingerprint;
    }

    /// <summary>One look at a source's plan per scope, so a cached definition and the version it is cached under agree.</summary>
    public (string Fingerprint, DataSourceRuntime.PlanEntry Entry) PlanOf(DataSourceDefinition source)
    {
        var fingerprint = fingerprints.GetValue(source, static s => s.ComputeFingerprint()) + ":" + (managed?.Revision(source.Connection) ?? "") + ":" + runtime.ProcedureRevision(source);
        return (fingerprint, plans.GetOrAdd(fingerprint, _ => runtime.Plan(source)));
    }

    // A definition is an immutable record, and a published data source's is the same instance from one request to the next.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DataSourceDefinition, string> fingerprints = new();

    /// <summary>A definition that does not read is logged as it is read, which is once per version, not per request.</summary>
    private T? Logged<T>(IPublishedContent node, Func<List<string>, T?> read) where T : class
    {
        var errors = new List<string>();
        var definition = read(errors);
        if (errors.Count > 0) logger.LogWarning("Published definition {Name} ({Key}) was ignored: {Errors}", node.Name, node.Key, string.Join(" ", errors));
        return definition;
    }


    private async Task LoadCoreAsync()
    {
        await sources.LoadAsync();
        var found = new List<PublishedListIndex.Candidate>();
        using (var reference = contexts.EnsureUmbracoContext())
        {
            if (reference.UmbracoContext.Content is { } cache)
                await foreach (var node in PublishedDefinitionNodes.OfType(cache, navigation, ListAlias))
                    found.Add(new(node.Key, Text(property => node.GetProperty(property)?.GetValue(), "alias"), () => ReadNode(node), alias => warnings.Hidden(node, alias)));
        }
        // Published only when the whole load succeeded, so a failed load never looks like an empty catalogue.
        lists = new PublishedListIndex(found);
    }

    /// <summary>A published list node's definition, cached by its published version and its source's version.</summary>
    private ListOfValuesDefinition? ReadNode(IPublishedContent node)
    {
        using var reference = contexts.EnsureUmbracoContext();
        Func<string, object?> value = property => node.GetProperty(property)?.GetValue();
        return runtime.Definition(node.Key, node.UpdateDate, () => Logged(node, errors => ReadList(node.Key, node.Name, value, errors)),
            SourceVersion(ListSource(node.Key, node.Name, value)));
    }

    private static string Text(Func<string, object?> value, string property) => value(property)?.ToString()?.Trim() ?? "";
}

/// <summary>
/// The published lists of one scope, in tree order, each read the first time a lookup needs it. A lookup by alias reads the lists
/// with that alias in tree order and stops at the first that reads, which is the list an eager read would have kept: of two with one
/// alias the first that reads wins. Enumerating reads every list, and reports each that an earlier one hides.
/// </summary>
internal sealed class PublishedListIndex : IReadOnlyDictionary<string, ListOfValuesDefinition>
{
    /// <param name="Alias">The alias the node's property holds, as the definition will read it.</param>
    /// <param name="Hidden">Reports a list that reads but whose alias an earlier list has.</param>
    internal sealed record Candidate(Guid Key, string Alias, Func<ListOfValuesDefinition?> Read, Action<string> Hidden);

    private readonly IReadOnlyList<Candidate> candidates;
    private readonly Lazy<ListOfValuesDefinition?>[] reads;
    private readonly Lazy<Dictionary<string, ListOfValuesDefinition>> all;

    public PublishedListIndex(IReadOnlyList<Candidate> candidates)
    {
        this.candidates = candidates;
        reads = candidates.Select(c => new Lazy<ListOfValuesDefinition?>(c.Read, LazyThreadSafetyMode.ExecutionAndPublication)).ToArray();
        all = new(ReadAll, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>The list a node key selects, whatever its alias; null when that node is not a published list or does not read.</summary>
    public ListOfValuesDefinition? FindByKey(Guid key)
    {
        for (var i = 0; i < candidates.Count; i++)
            if (candidates[i].Key == key) return reads[i].Value;
        return null;
    }

    public bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out ListOfValuesDefinition value)
    {
        if (all.IsValueCreated) return all.Value.TryGetValue(key, out value);
        for (var i = 0; i < candidates.Count; i++)
        {
            if (!candidates[i].Alias.Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
            if (reads[i].Value is { } list && list.Alias.Equals(key, StringComparison.OrdinalIgnoreCase)) { value = list; return true; }
        }
        // A definition's alias is the node's alias property, so no list with another property value can have this alias.
        value = default!;
        return false;
    }

    private Dictionary<string, ListOfValuesDefinition> ReadAll()
    {
        var lists = new Dictionary<string, ListOfValuesDefinition>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < candidates.Count; i++)
            if (reads[i].Value is { } list && !lists.TryAdd(list.Alias, list)) candidates[i].Hidden(list.Alias);
        return lists;
    }

    public ListOfValuesDefinition this[string key] => TryGetValue(key, out var value) ? value : throw new KeyNotFoundException(key);
    public bool ContainsKey(string key) => TryGetValue(key, out _);
    public IEnumerable<string> Keys => all.Value.Keys;
    public IEnumerable<ListOfValuesDefinition> Values => all.Value.Values;
    public int Count => all.Value.Count;
    public IEnumerator<KeyValuePair<string, ListOfValuesDefinition>> GetEnumerator() => all.Value.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// One message per configured alias replaced in this process, including the first request after startup, and one per
/// published version of a node left out because an earlier node has its alias.
/// </summary>
public sealed class PublishedDefinitionWarnings(ILogger<PublishedDefinitionWarnings> logger)
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> logged = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid Key, DateTime Updated), byte> hidden = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid Page, Guid Block, DateTime Updated), byte> unresolvedForms = new();
    /// <summary>Returns true once per published version of a form block so resolution failures can be logged once.</summary>
    public bool FirstFormFailure(Guid page, Guid block, DateTime updated) => unresolvedForms.TryAdd((page, block, updated), 0);
    public void Replaced(string alias) { if (logged.TryAdd(alias, 0)) logger.LogInformation("Published report {Alias} replaces the configured report of the same name.", alias); }
    public void Hidden(IPublishedContent node, string alias)
    {
        if (hidden.TryAdd((node.Key, node.UpdateDate), 0))
            logger.LogWarning("Published definition {Name} ({Key}) was ignored: an earlier published definition has the alias {Alias}.", node.Name, node.Key, alias);
    }
}
