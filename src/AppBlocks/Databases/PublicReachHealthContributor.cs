using System.Security.Claims;
using System.Text.Json;
using AurorisNet.AppBlocks.Api;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core.Models.Blocks;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Services.Navigation;
using Umbraco.Cms.Core.Web;
using Umbraco.Extensions;

namespace AurorisNet.AppBlocks.Databases;

/// <summary>
/// Lists what someone with no account reaches on the published site: forms and the blocks that bind a resource of their own on pages
/// without Public Access, which no enclosing Security condition hides from them, and API endpoints whose access is Public. It asks the
/// engine's own rules (<see cref="AppPageAccess.IsOpen"/>, <see cref="BlockConditions"/>, <see cref="FormResourceAccess"/>,
/// <see cref="SqlDataSource.AllowsAnonymousRead"/>, <see cref="SqlDataSource.MayWriteAsync"/> and
/// <see cref="DataSourceQueries.AllowsAnonymousRead"/>) and changes nothing. It runs only when someone opens the Health Check screen,
/// walks at most <see cref="MaxPages"/> published nodes, and reports a failure to read something as a line rather than throwing.
/// </summary>
internal sealed class PublicReachHealthContributor(IServiceProvider services) : IAppBlocksHealthReporter
{
    public const int MaxPages = 5000;
    private static ClaimsPrincipal Anonymous => AppPageAccess.Anonymous;

    public string Label => "Anonymous access";

    public async Task<IReadOnlyList<AppBlocksHealthLine>> ReportAsync(CancellationToken ct)
    {
        var items = new List<PublicReachItem>();
        var pages = 0;
        var capReached = false;
        var policies = 0;
        var antiSpam = false;
        try
        {
            // Resolved here rather than injected, so that a service a site removed is a reported line, not a health check that fails.
            var plugins = services.GetServices<IAppBlockPlugin>().ToArray();
            antiSpam = plugins.Any(plugin => plugin.Alias == AppBlocksAliases.AppAntiSpam);
            policies = services.GetServices<IDataSourcePolicy>().Count();
            var scan = new Scan(services, plugins, antiSpam, items, ct);
            try { (pages, capReached) = await scan.PagesAsync(); }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                items.Add(new(PublicReach.NotChecked, "Published pages", "could not be read: " + DatabaseProviderError.Describe(error)));
            }
            try { await scan.EndpointsAsync(); }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                items.Add(new(PublicReach.NotChecked, "API endpoints", "could not be read: " + DatabaseProviderError.Describe(error)));
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            items.Add(new(PublicReach.NotChecked, "Anonymous access", "could not be checked: " + DatabaseProviderError.Describe(error)));
        }
        return PublicReachReport.Lines(items, new(pages, capReached, MaxPages, policies, antiSpam));
    }

    private enum ReadOnlyState { Open, Locked, DependsOnRecord }

    /// <summary>One walk of the published site, in one service scope and one Umbraco context.</summary>
    private sealed class Scan(IServiceProvider services, IAppBlockPlugin[] plugins, bool antiSpam, List<PublicReachItem> items, CancellationToken ct)
    {
        private readonly AppPageAccess access = services.GetRequiredService<AppPageAccess>();
        private readonly BlockConditions conditions = services.GetRequiredService<BlockConditions>();
        private readonly FormResourceRegistry resources = services.GetRequiredService<FormResourceRegistry>();
        private readonly PublishedDataCatalog dataCatalog = services.GetRequiredService<PublishedDataCatalog>();
        private readonly DataSourceCatalog sources = services.GetRequiredService<DataSourceCatalog>();
        private readonly DataSourceQueries queries = services.GetRequiredService<DataSourceQueries>();
        private readonly DataSourceRuntime runtime = services.GetRequiredService<DataSourceRuntime>();
        private readonly bool reports = plugins.Any(plugin => plugin.Alias == AppBlocksAliases.AppReport);
        private readonly bool schedules = plugins.Any(plugin => plugin.Alias == AppBlocksAliases.AppSchedule);

        /// <summary>
        /// Walks the published tree from its roots, as the catalogs and the report-block listing do. A node that is not published hides its
        /// descendants from visitors, and a node under Public Access protects them, so neither branch is entered.
        /// </summary>
        public async Task<(int Pages, bool CapReached)> PagesAsync()
        {
            var contexts = services.GetRequiredService<IUmbracoContextFactory>();
            var navigation = services.GetRequiredService<IDocumentNavigationQueryService>();
            using var reference = contexts.EnsureUmbracoContext();
            if (reference.UmbracoContext.Content is not { } cache || !navigation.TryGetRootKeys(out var roots)) return (0, false);
            await sources.LoadAsync();
            var pending = new Stack<(Guid Key, string Parent)>(roots.Reverse().Select(key => (key, "")));
            var visited = 0;
            while (pending.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                if (visited >= MaxPages) return (visited, true);
                var (key, parent) = pending.Pop();
                if (await cache.GetByIdAsync(key, false) is not { } page) continue;
                visited++;
                if (!access.IsOpen(page)) continue;
                var path = parent.Length == 0 ? page.Name : parent + " / " + page.Name;
                if (navigation.TryGetChildrenKeys(key, out var children))
                    foreach (var child in children.Reverse()) pending.Push((child, path));
                if (!BlockDefinitionKeys.HasBlocks(page.ContentType)) continue;
                var where = $"page \"{path}\" (key {page.Key})";
                var cultures = page.Cultures.Count > 0 ? page.Cultures.Keys.Cast<string?>().ToArray() : [null];
                foreach (var culture in cultures)
                {
                    try { await PageAsync(page, where, culture); }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        items.Add(new(PublicReach.NotChecked, where, "could not be checked: " + DatabaseProviderError.Describe(error), culture));
                    }
                }
            }
            return (visited, false);
        }

        private async Task PageAsync(IPublishedContent page, string where, string? culture)
        {
            var blocks = AppBlockContent.Blocks(page, culture);
            foreach (var block in AppBlockContent.Flatten(blocks, culture).ToArray())
            {
                var alias = block.Content.ContentType.Alias;
                if (alias is not (AppBlocksAliases.AppForm or AppBlocksAliases.AppTabular or AppBlocksAliases.AppAttachments or AppBlocksAliases.AppReport or AppBlocksAliases.AppSchedule)) continue;
                var start = items.Count;
                try
                {
                    if (AppBlockContent.PathTo(blocks, block.ContentKey, culture) is not { } path
                        || !await conditions.AllowsPathAsync(page, path, Anonymous, culture, ct)) continue;
                    switch (alias)
                    {
                        case AppBlocksAliases.AppForm: await FormAsync(page, blocks, block, path, where, culture); break;
                        case AppBlocksAliases.AppTabular: await TabularAsync(page, blocks, block, path, where, culture); break;
                        case AppBlocksAliases.AppAttachments: await AttachmentsAsync(page, block, path, where, culture); break;
                        case AppBlocksAliases.AppReport when reports: Report(block, where, culture); break;
                        case AppBlocksAliases.AppSchedule when schedules: Schedule(block, where, culture); break;
                    }
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    items.Add(new(PublicReach.NotChecked, where, $"{Describe(block, culture)} could not be checked: {DatabaseProviderError.Describe(error)}", culture));
                }
                for (var i = start; i < items.Count; i++) items[i] = items[i] with { Block = block.ContentKey };
            }
        }

        private async Task FormAsync(IPublishedContent page, BlockGridModel blocks, BlockGridItem block, IReadOnlyList<BlockGridItem> path, string where, string? culture)
        {
            // A form that does not resolve shows as unavailable to everyone, so nobody reaches its resource through it.
            if (await FormDefinition.ResolveAsync(page, block.ContentKey, resources, dataCatalog, culture, plugins) is not { } form) return;
            var what = Describe(block, culture);
            bool? guarded = antiSpam ? await HasAntiSpamAsync(page, blocks, form, culture) : null;
            if (form.Resource is not SqlDataSource source)
            {
                if (FormResourceAccess.Refusal(form.Resource, Anonymous) is not null) return;
                items.Add(new(PublicReach.VerifyInCode, where, $"{what} uses the form class {form.Resource.Alias}{AntiSpamText(guarded)}", culture));
                if (guarded == false) items.Add(new(PublicReach.WithoutAntiSpam, where, $"{what} (form class {form.Resource.Alias}, which decides in code whether it accepts anonymous submissions)", culture));
                return;
            }
            if (source.Problem is { } problem)
            {
                items.Add(new(PublicReach.NotChecked, where, $"{what}: the data source {Name(source.Definition)} cannot run, so its access was not checked ({problem})", culture));
                return;
            }
            var writes = !form.ViewOnly && source.Definition.AllowsWrites && await source.MayWriteAsync(Anonymous, ct);
            var state = writes ? await ReadOnlyAsync(page, path, culture) : ReadOnlyState.Open;
            if (state == ReadOnlyState.Locked) writes = false;
            if (writes)
            {
                items.Add(Write(source.Definition, guarded == true, where, $"{what} writes to the data source {Name(source.Definition)}{Limits(source.Definition)}{AntiSpamText(guarded)}{RecordText(state)}", culture));
                if (guarded == false) items.Add(new(PublicReach.WithoutAntiSpam, where, $"{what} (data source {Name(source.Definition)})", culture));
            }
            else if (source.AllowsAnonymousRead)
                items.Add(new(PublicReach.Read, where, $"{what} reads the data source {Name(source.Definition)}", culture));
        }

        /// <summary>
        /// A tabular block's rows come from its own data source, for the record its owner loads: the enclosing form's resource or the one
        /// it names. The owner must load for the visitor, and the rows' source decides what they read and write.
        /// </summary>
        private async Task TabularAsync(IPublishedContent page, BlockGridModel blocks, BlockGridItem block, IReadOnlyList<BlockGridItem> path, string where, string? culture)
        {
            var what = Describe(block, culture);
            var selection = block.Content.Value<string>("dataSource", culture: culture)?.Trim();
            if (string.IsNullOrEmpty(selection)) return;
            if (await resources.FindAsync(selection) is not SqlDataSource rows)
            {
                items.Add(new(PublicReach.NotChecked, where, $"{what}: its rows' data source {selection} is not a published SQL data source", culture));
                return;
            }
            if (await OwnerAsync(page, blocks, block, culture) is not { } owner) return;
            if (FormResourceAccess.Refusal(owner, Anonymous) is not null) return;
            if (rows.Problem is { } problem)
            {
                items.Add(new(PublicReach.NotChecked, where, $"{what}: the data source {Name(rows.Definition)} cannot run, so its access was not checked ({problem})", culture));
                return;
            }
            var writes = !block.Content.Value<bool>("readOnly", culture: culture) && rows.Definition.AllowsWrites && await rows.MayWriteAsync(Anonymous, ct);
            var state = writes ? await ReadOnlyAsync(page, path, culture) : ReadOnlyState.Open;
            if (state == ReadOnlyState.Locked) writes = false;
            if (!writes && !rows.AllowsAnonymousRead) return;
            var verb = writes ? "anyone can write" : "anyone can read";
            if (owner is not SqlDataSource ownerSource)
            {
                items.Add(new(PublicReach.VerifyInCode, where, $"{what} shows rows of the data source {Name(rows.Definition)}, which {verb}, for the records the form class {owner.Alias} loads", culture));
                return;
            }
            if (ownerSource.Problem is { } ownerProblem)
            {
                items.Add(new(PublicReach.NotChecked, where, $"{what}: its owner data source {Name(ownerSource.Definition)} cannot run, so its access was not checked ({ownerProblem})", culture));
                return;
            }
            if (!ownerSource.AllowsAnonymousRead) return;
            items.Add(writes
                ? Write(rows.Definition, false, where, $"{what} writes to the data source {Name(rows.Definition)}{Limits(rows.Definition)}{RecordText(state)}", culture)
                : new(PublicReach.Read, where, $"{what} reads the data source {Name(rows.Definition)}", culture));
        }

        /// <summary>Attachments that name an owner of their own; those owned by the enclosing form follow that form, which is listed itself.</summary>
        private async Task AttachmentsAsync(IPublishedContent page, BlockGridItem block, IReadOnlyList<BlockGridItem> path, string where, string? culture)
        {
            var selection = block.Content.Value<string>("ownerResource", culture: culture)?.Trim();
            if (string.IsNullOrEmpty(selection)) return;
            var what = Describe(block, culture);
            if (await resources.FindAsync(selection) is not { } owner)
            {
                items.Add(new(PublicReach.NotChecked, where, $"{what}: its owner resource {selection} is not registered", culture));
                return;
            }
            if (FormResourceAccess.Refusal(owner, Anonymous) is not null) return;
            if (owner is not SqlDataSource source)
            {
                var files = owner is Attachments.IAttachmentOwner or Attachments.IAddOnlyAttachmentOwner
                    ? "decides in code who reads and changes the files" : "decides in code who reads the files; it does not let anyone without an account change them";
                items.Add(new(PublicReach.VerifyInCode, where, $"{what} belongs to records of the form class {owner.Alias}, which {files}", culture));
                return;
            }
            if (source.Problem is { } problem)
            {
                items.Add(new(PublicReach.NotChecked, where, $"{what}: its owner data source {Name(source.Definition)} cannot run, so its access was not checked ({problem})", culture));
                return;
            }
            if (!source.AllowsAnonymousRead) return;
            var writes = !block.Content.Value<bool>("readOnly", culture: culture) && await source.MayWriteAsync(Anonymous, ct);
            var state = writes ? await ReadOnlyAsync(page, path, culture) : ReadOnlyState.Open;
            if (state == ReadOnlyState.Locked) writes = false;
            items.Add(writes
                ? Write(source.Definition, false, where, $"{what} lets anyone add and change files of records of the data source {Name(source.Definition)}{Limits(source.Definition)}{RecordText(state)}", culture)
                : new(PublicReach.Read, where, $"{what} lets anyone read files of records of the data source {Name(source.Definition)}", culture));
        }

        /// <summary>A report block reads a published data source or a table or query of its own, which follows the page as Public does.</summary>
        private void Report(BlockGridItem block, string where, string? culture)
        {
            var what = Describe(block, culture);
            var selection = block.Content.Value<string>("dataSource", culture: culture);
            if (string.IsNullOrWhiteSpace(selection)) return;
            string kind, connection, text;
            try
            {
                using var document = JsonDocument.Parse(selection);
                string Text(string name) => document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(name, out var value)
                    && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : "";
                (kind, connection, text) = (Text("kind"), Text("connection"), Text("source"));
            }
            catch (JsonException)
            {
                items.Add(new(PublicReach.NotChecked, where, $"{what}: its source setting could not be read", culture));
                return;
            }
            if (kind == "dataSource")
            {
                if (Find(text) is not { } source)
                {
                    items.Add(new(PublicReach.NotChecked, where, $"{what}: its data source {text} is not published", culture));
                    return;
                }
                if (source.Problem is { } problem)
                    items.Add(new(PublicReach.NotChecked, where, $"{what}: the data source {Name(source.Definition)} cannot run, so its access was not checked ({problem})", culture));
                else if (source.AllowsAnonymousRead)
                    items.Add(new(PublicReach.Read, where, $"{what} lets anyone view, query and export the data source {Name(source.Definition)}", culture));
                return;
            }
            if (kind is not ("table" or "sql") || text.Length == 0)
            {
                items.Add(new(PublicReach.NotChecked, where, $"{what}: its source setting is not a table, query or data source", culture));
                return;
            }
            // The report plugin's own source for a block: Public, following the page's access.
            var own = new DataSourceDefinition {
                Key = block.ContentKey, Name = "Report " + block.ContentKey.ToString("N"), Alias = "appblocks-block-" + block.ContentKey.ToString("N"),
                Connection = connection, Source = text, Access = DataSourceAccess.Public,
            };
            var described = kind == "table" ? $"its own table {text}" : "its own SQL query";
            if (runtime.Plan(own) is { Plan: null } entry)
                items.Add(new(PublicReach.NotChecked, where, $"{what}: {described} cannot be read, so its access was not checked ({entry.Problem})", culture));
            else if (queries.AllowsAnonymousRead(own))
                items.Add(new(PublicReach.Read, where, $"{what} lets anyone view, query and export {described} on the connection {connection}", culture));
        }

        /// <summary>A schedule shows its data to someone anonymous when both of its data sources allow that.</summary>
        private void Schedule(BlockGridItem block, string where, string? culture)
        {
            var what = Describe(block, culture);
            var found = new List<SqlDataSource>();
            foreach (var property in new[] { "rowsSource", "barsSource" })
            {
                var selection = block.Content.Value<string>(property, culture: culture)?.Trim();
                if (string.IsNullOrEmpty(selection)) return;
                if (Find(selection) is not { } source)
                {
                    items.Add(new(PublicReach.NotChecked, where, $"{what}: its data source {selection} is not published", culture));
                    return;
                }
                if (source.Problem is { } problem)
                {
                    items.Add(new(PublicReach.NotChecked, where, $"{what}: the data source {Name(source.Definition)} cannot run, so its access was not checked ({problem})", culture));
                    return;
                }
                found.Add(source);
            }
            if (found.All(source => source.AllowsAnonymousRead))
                items.Add(new(PublicReach.Read, where, $"{what} reads the data sources {string.Join(" and ", found.Select(source => Name(source.Definition)))}", culture));
        }

        /// <summary>Endpoints have no page: the source's access alone decides, as it does for every request to them.</summary>
        public async Task EndpointsAsync()
        {
            var catalog = services.GetRequiredService<ApiEndpointCatalog>();
            await catalog.LoadAsync();
            var basePath = ApiEndpointRoutes.BasePath(services.GetService<IConfiguration>());
            foreach (var endpoint in catalog.Endpoints)
            {
                ct.ThrowIfCancellationRequested();
                var where = $"{basePath}/{endpoint.Route}";
                var what = $"endpoint \"{endpoint.Name}\" reads {(endpoint.PicksSource ? "the data source " + Name(endpoint.Source) : "its own SQL")}";
                try
                {
                    if (runtime.Plan(endpoint.Source) is { Plan: null } entry)
                        items.Add(new(PublicReach.NotChecked, where, $"endpoint \"{endpoint.Name}\": its source cannot be read, so its access was not checked ({entry.Problem})"));
                    else if (queries.AllowsAnonymousRead(endpoint.Source))
                        items.Add(new(PublicReach.Endpoint, where, what));
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    items.Add(new(PublicReach.NotChecked, where, $"endpoint \"{endpoint.Name}\" could not be checked: {DatabaseProviderError.Describe(error)}"));
                }
            }
        }

        /// <summary>The block's owner: the resource it names, or else the resource of the form it sits in; null when it has neither.</summary>
        private async Task<IFormResource?> OwnerAsync(IPublishedContent page, BlockGridModel blocks, BlockGridItem block, string? culture)
        {
            var named = block.Content.Value<string>("ownerResource", culture: culture)?.Trim();
            if (!string.IsNullOrEmpty(named)) return await resources.FindAsync(named);
            var form = AppBlockContent.Flatten(blocks, culture).FirstOrDefault(item => item.Content.ContentType.Alias == AppBlocksAliases.AppForm
                && AppBlockContent.Flatten(item.Areas.SelectMany(area => area), culture).Any(child => child.ContentKey == block.ContentKey));
            return form is null ? null : (await FormDefinition.ResolveAsync(page, form.ContentKey, resources, dataCatalog, culture, plugins))?.Resource;
        }

        /// <summary>Whether an Anti-spam block in the form guards a submission from someone anonymous: one their Security conditions keep.</summary>
        private async Task<bool> HasAntiSpamAsync(IPublishedContent page, BlockGridModel blocks, FormDefinition form, string? culture)
        {
            foreach (var item in form.BlocksOf(AppBlocksAliases.AppAntiSpam))
                if (AppBlockContent.PathTo(blocks, item.ContentKey, culture) is { } path && await conditions.AllowsPathAsync(page, path, Anonymous, culture, ct)) return true;
            return false;
        }

        /// <summary>
        /// Whether Read Only locks the block for someone anonymous. A condition that compares a value of the record cannot be decided
        /// without a record; this check then reports the block as writable, with a note.
        /// </summary>
        private async Task<ReadOnlyState> ReadOnlyAsync(IPublishedContent page, IReadOnlyList<BlockGridItem> path, string? culture)
        {
            if (!await conditions.ReadOnlyOnPathAsync(page, path, Anonymous, culture, ct)) return ReadOnlyState.Open;
            return path.Any(DependsOnRecord) ? ReadOnlyState.DependsOnRecord : ReadOnlyState.Locked;
        }

        private static bool DependsOnRecord(BlockGridItem item) => item.Content.GetProperty(BlockConditions.ReadOnly)?.GetValue() is BlockListModel list
            && list.Any(entry => BlockConditions.IsComparison(entry.Content.Value<string>("comparison")));

        private SqlDataSource? Find(string selection) => AppBlockValues.DocumentKey(selection) is { } key
            ? sources.FindByKey(key) : sources.DataSources.FirstOrDefault(source => source.Alias == selection);

        private static PublicReachItem Write(DataSourceDefinition source, bool guarded, string where, string what, string? culture)
            => new(guarded || source.RowRestriction is not null || source.Handler is not null ? PublicReach.LimitedWrite : PublicReach.OpenWrite, where, what, culture);

        private static string Limits(DataSourceDefinition source) => (source.RowRestriction is not null, source.Handler) switch {
            (true, { } handler) => $", limited by its row restriction and the backing class {handler}",
            (true, null) => ", limited by its row restriction",
            (false, { } handler) => $", limited by the backing class {handler}",
            _ => "",
        };

        private static string AntiSpamText(bool? guarded) => guarded switch { true => ", with an Anti-spam block", false => ", without an Anti-spam block", null => "" };

        private static string RecordText(ReadOnlyState state) => state == ReadOnlyState.DependsOnRecord
            ? " (a Read Only condition depends on the record, so some records may be locked)" : "";

        private static string Name(DataSourceDefinition source) => source.Name == source.Alias ? source.Alias : $"\"{source.Name}\" ({source.Alias})";

        private static string Describe(BlockGridItem block, string? culture)
        {
            var kind = block.Content.ContentType.Alias switch {
                AppBlocksAliases.AppForm => "form", AppBlocksAliases.AppTabular => "tabular form", AppBlocksAliases.AppAttachments => "attachments block",
                AppBlocksAliases.AppReport => "report", AppBlocksAliases.AppSchedule => "schedule", var alias => alias,
            };
            var heading = block.Content.Value<string>("heading", culture: culture)?.Trim();
            return string.IsNullOrEmpty(heading) ? $"{kind} {block.ContentKey}" : $"{kind} \"{heading}\"";
        }
    }
}
