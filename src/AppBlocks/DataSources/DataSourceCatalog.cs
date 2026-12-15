using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Notifications;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Services.Navigation;
using Umbraco.Cms.Core.Strings;
using Umbraco.Cms.Core.Web;
using AurorisNet.AppBlocks.Authentication;
using AurorisNet.AppBlocks.Forms;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AurorisNet.AppBlocks.DataSources;

/// <summary>
/// The published data sources, beside the C# resources in <c>FormResourceRegistry</c>: every published
/// <c>sqlDataSource</c> with a published path, in tree order. Read once per request scope; a
/// definition that does not read is logged and left out, and of two nodes with one alias the first wins.
/// </summary>
public sealed class DataSourceCatalog(IUmbracoContextFactory contexts, IDocumentNavigationQueryService navigation, IMemberGroupService groups,
    DataSourceRuntime runtime, IDataSourceUserResolver users, IEnumerable<IDataSourcePolicy> policies, ILogger<DataSourceCatalog> logger,
    BindVariableProviders? providers = null, DataSourceHandlers? handlers = null, IProcedureInvoker? procedures = null) : IFormResourceProvider
{
    private IReadOnlyList<SqlDataSource>? sources;
    private Dictionary<Guid, SqlDataSource>? byKey;

    private Task? loading;

    /// <summary>Reads the published data sources once per scope; a read that failed is thrown to its callers and tried again by the next one.</summary>
    public Task LoadAsync()
    {
        if (loading is { IsFaulted: true } or { IsCanceled: true }) loading = null;
        return loading ??= LoadCoreAsync();
    }

    public IReadOnlyList<SqlDataSource> DataSources => sources ?? throw new NotLoadedException(typeof(DataSourceCatalog));
    public SqlDataSource? FindByKey(Guid key) { _ = DataSources; return byKey?.GetValueOrDefault(key); }
    IEnumerable<IFormResource> IFormResourceProvider.Resources => DataSources;
    IFormResource? IFormResourceProvider.FindByKey(Guid key) => FindByKey(key);

    async Task<IEnumerable<IFormResource>> IFormResourceProvider.GetResourcesAsync() { await LoadAsync(); return DataSources; }

    private async Task LoadCoreAsync()
    {
        var found = new List<SqlDataSource>();
        var keys = new Dictionary<Guid, SqlDataSource>();
        // Published only when the whole read succeeded, so a failed read never looks like an empty catalogue.
        using var reference = contexts.EnsureUmbracoContext();
        if (reference.UmbracoContext.Content is not { } cache) { (sources, byKey) = (found, keys); return; }
        var allGroups = (await groups.GetAllAsync()).ToArray();
        var groupVersion = System.Text.Json.JsonSerializer.Serialize(allGroups.OrderBy(g => g.Key).Select(g => new { g.Key, g.Name }));
        await foreach (var node in PublishedDefinitionNodes.OfType(cache, navigation, DataSourceSchema.SqlAlias))
        {
            var definition = runtime.Definition(node.Key, node.UpdateDate, () => {
                var errors = new List<string>();
                var read = DataSourceDefinition.Read(node.Key, node.Name, alias => node.GetProperty(alias)?.GetValue(),
                    picked => AurorisNet.AppBlocks.Authentication.MemberGroupNames.Resolve(allGroups, picked, failOnMissing: true), errors);
                if (read is null) logger.LogWarning("Data source {Name} ({Key}) is left out: {Errors}", node.Name, node.Key, string.Join(" ", errors));
                return read;
            }, groupVersion);
            if (definition is null) continue;
            var sql = new SqlDataSource(definition, runtime, users, policies, providers, handlers, procedures);
            keys.TryAdd(definition.Key, sql);
            if (found.Any(source => source.Alias == definition.Alias))
            {
                logger.LogWarning("Data source {Name} ({Key}) is left out of alias lookups: an earlier data source has the alias {Alias}.", node.Name, node.Key, definition.Alias);
                continue;
            }
            found.Add(sql);
        }
        (sources, byKey) = (found, keys);
    }
}

/// <summary>
/// Publishing a data source checks it against its database: a definition that would fail at run time, such as an
/// unregistered connection, a column that is not there, a key that does not identify one row or an unknown bind
/// variable, is refused with every reason at once. Its alias must also be free among the C# resources and the
/// other published data sources, and the backing class it names must be registered.
/// </summary>
public sealed class DataSourcePublishValidator(DataSourceRuntime runtime, IMemberGroupService groups, DataSourceCatalog catalog,
    IEnumerable<IFormResource> code, DataSourceHandlers? handlers = null, Code.ICompiledTypes? compiled = null, BindVariableProviders? providers = null,
    Umbraco.Cms.Core.Security.IBackOfficeSecurityAccessor? security = null, Authentication.ApplicationAccessPolicy? access = null)
    : INotificationAsyncHandler<ContentPublishingNotification>
{
    public async Task HandleAsync(ContentPublishingNotification notification, CancellationToken cancellationToken)
    {
        var nodes = notification.PublishedEntities.Where(c => c.ContentType.Alias == DataSourceSchema.SqlAlias).ToArray();
        if (nodes.Length == 0) return;
        if (nodes.Select(node => access.Refusal(security, node, "Only AppBlocks administrators may publish SQL data sources.")).FirstOrDefault(r => r is not null) is { } refusal)
        {
            notification.CancelOperation(new EventMessage("Data source", refusal, EventMessageType.Error));
            return;
        }
        foreach (var content in nodes)
        {
            var warnings = new List<string>();
            var errors = await ValidateAsync(content.Key, content.Name ?? "", alias => content.GetValue(alias), warnings);
            if (errors.Count > 0)
            {
                notification.CancelOperation(new EventMessage("Data source", (content.Name ?? "Data source") + ": " + string.Join(" ", errors), EventMessageType.Error));
                continue;
            }
            if (Warning(content.Key, content.Name ?? "", alias => content.GetValue(alias)) is { } warning) warnings.Insert(0, warning);
            if (warnings.Count > 0)
                notification.Messages.Add(new EventMessage("Data source", (content.Name ?? "Data source") + ": " + string.Join(" ", warnings), EventMessageType.Warning));
        }
    }

    /// <summary>
    /// What publishing warns about without refusing: <c>:APP.</c> names no bind variable provider declares. A warning, because the
    /// providers are code, which may arrive after the content that names their values; until then such a name binds NULL.
    /// </summary>
    public string? Warning(Guid key, string name, Func<string, object?> value)
        => providers is not null && DataSourceDefinition.Read(key, name, value, _ => [], new List<string>()) is { } definition
            ? providers.UndeclaredWarning(definition.ApplicationNames()) : null;

    /// <param name="value">Returns the value of a property of the node being published.</param>
    public Task<IReadOnlyList<string>> ValidateAsync(Guid key, string name, Func<string, object?> value) => ValidateAsync(key, name, value, new List<string>());

    /// <param name="value">Returns the value of a property of the node being published.</param>
    /// <param name="warnings">Receives what the database check reports without refusing, such as writes through a view.</param>
    public async Task<IReadOnlyList<string>> ValidateAsync(Guid key, string name, Func<string, object?> value, ICollection<string> warnings)
    {
        var errors = new List<string>();
        var allGroups = (await groups.GetAllAsync()).ToArray();
        var definition = DataSourceDefinition.Read(key, name, value,
            picked => AurorisNet.AppBlocks.Authentication.MemberGroupNames.Resolve(allGroups, picked, failOnMissing: true), errors);
        await catalog.LoadAsync();
        if (definition is null) return errors;
        if (code.Concat(compiled?.Create<IFormResource>() ?? []).Any(resource => resource.Alias == definition.Alias))
            errors.Add($"The alias {definition.Alias} belongs to a registered form class. Choose another alias.");
        if (catalog.DataSources.FirstOrDefault(source => source.Alias == definition.Alias && source.Definition.Key != key) is { } other)
            errors.Add($"The alias {definition.Alias} is already used by the data source {other.Definition.Name}.");
        if (definition.Handler is { } handler && handlers?.Find(handler) is null)
            errors.Add($"The backing class {handler} is not registered in code; choose a registered one or clear it.");
        errors.AddRange(runtime.Validate(definition, warnings));
        return errors;
    }
}

/// <summary>
/// Gives data source, list of values and API endpoint nodes, and the companions' definition nodes they register with
/// <see cref="KeySegmentContentTypes.Add"/>, a URL segment of their own key, so a node named like a page
/// ("Orders") can never take that page's URL. The nodes have no template, so their own URLs show nothing.
/// </summary>
public sealed class DataSourceUrlSegmentProvider(KeySegmentContentTypes? registered = null) : IUrlSegmentProvider
{
    private static readonly string[] Aliases = [DataSourceSchema.RootAlias, DataSourceSchema.SqlAlias, PublishedDataCatalog.ListAlias, Blocks.AppBlocksAliases.ApiEndpoints, Blocks.AppBlocksAliases.ApiEndpoint];

    public string? GetUrlSegment(IContentBase content, string? culture = null)
        => Aliases.Contains(content.ContentType.Alias) || registered?.Contains(content.ContentType.Alias) == true
            ? "data-source-" + content.Key.ToString("N") : null;
}

public static class DataSourceExtensions
{
    /// <summary>
    /// Registers the data source engine: published <c>sqlDataSource</c> nodes become form resources by alias,
    /// publishing validates them against their database, and their URLs stay out of the way of pages. Connections
    /// are the ones registered with AppBlocks. Add <see cref="IDataSourcePolicy"/> implementations for
    /// rules a row restriction cannot express, and <see cref="IDataSourceHandler"/> backing classes for data sources to pick.
    /// </summary>
    public static IUmbracoBuilder AddDataSources(this IUmbracoBuilder builder)
    {
        builder.AddDataSourceRuntime();
        builder.Services.AddScoped<DataSourceCatalog>();
        builder.Services.AddScoped<IFormResourceProvider>(services => services.GetRequiredService<DataSourceCatalog>());
        builder.AddNotificationAsyncHandler<ContentPublishingNotification, DataSourcePublishValidator>();
        builder.UrlSegmentProviders().Insert<DataSourceUrlSegmentProvider>();
        builder.AddPublishedDataDefinitions();
        return builder;
    }
}
