using System.Text.Json;
using AurorisNet.AppBlocks.InteractiveReports.Connections;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.Authentication;
using AurorisNet.AppBlocks.InteractiveReports.Reports;
using InteractiveReport.AspNetCore;
using InteractiveReport.Core.Definitions;
using Umbraco.Cms.Core.Services.Navigation;
using Umbraco.Cms.Core.Web;
using InteractiveReport.Core.Model;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Extensions;
using AurorisNet.AppBlocks.InteractiveReports.DataSources;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;

namespace AurorisNet.AppBlocks.InteractiveReports.Blocks;

internal sealed class PublishedReportBlocks(AppBlockContent content, ReportDefinitionCompiler compiler, PublishedReportCatalog catalog,
    DataSourceReportBindings bindings, IUmbracoContextFactory contexts, IDocumentNavigationQueryService navigation,
    ConnectionCatalog? managed = null, AurorisNet.AppBlocks.DocumentOutput.IAppDocumentLinks? documents = null,
    IHttpContextAccessor? http = null, AppPageAccess? pages = null, FormResourceRegistry? formResources = null, PublishedDataCatalog? dataCatalog = null,
    ILogger<AppReportDefinitionStore>? logger = null, IDataSourceUserResolver? users = null, Umbraco.Cms.Core.Services.IMemberGroupService? memberGroups = null,
    IEnumerable<IAppBlockPlugin>? plugins = null, BlockConditions? conditions = null, ListOfValuesService? lists = null,
    SiteTimeZoneStore? zones = null) : IReportBlockSource
{
    /// <summary>Blocks already reported for an Open link without a key column, so the log says it once per block, not per request.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, bool> MissingKeyColumnLogged = new();
    /// <summary>Blocks already reported for a starting view that does not read, likewise once per block.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, bool> InvalidStartingViewLogged = new();
    /// <summary>Blocks already reported for their parameters, or for a report that cannot be read, likewise once per block and reason.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid, string), bool> ParametersLogged = new();
    private bool CallerIsAnonymous => http?.HttpContext is { } context && context.User.Identity?.IsAuthenticated != true;

    /// <summary>
    /// A block's report-level gate. It keeps its page's Public Access for anyone signed in. An anonymous visitor passes only on
    /// a page with none, and only when reading the source binds nothing about the caller; otherwise the engine asks them to sign in.
    /// </summary>
    private ReportAuthorization BlockAuthorization(IPublishedContent page, DataSourceDefinition source)
        => CallerIsAnonymous && pages?.IsOpen(page) == true && !catalog.RequiresSignedInReader(source)
            ? new ReportAuthorization { AllowAnonymous = true }
            : new ReportAuthorization { Policy = AppPagePolicyProvider.Name(page.Key, null) };

    public async ValueTask<ReportDefinitionAuthorization?> FindAuthorization(string name, CancellationToken ct = default)
    {
        if (await ReportBlocks.ResolveAsync(content, name) is not { } instance) return null;
        if (instance.Block.Content.Value<string>("dataSource", culture: instance.Culture) is { Length: > 0 } selection)
        {
            return await catalog.ResolveBlockSourceAsync(instance.Block.Content.Key, selection, new List<string>()) is { } source
                ? new(name, BlockAuthorization(instance.Page, source)) : null;
        }
        return null;
    }

    public async Task<DataSourceDefinition?> ResolveSourceAsync(string name)
    {
        if (await ReportBlocks.ResolveAsync(content, name) is not { } instance) return null;
        var selection = instance.Block.Content.Value<string>("dataSource", culture: instance.Culture) ?? "";
        return await catalog.ResolveBlockSourceAsync(instance.Block.Content.Key, selection, new List<string>());
    }

    public async Task<IReadOnlyList<AdministrationSource>> ListAsync(CancellationToken ct)
    {
        var sources = new List<AdministrationSource>();
        using var reference = contexts.EnsureUmbracoContext();
        if (navigation.TryGetRootKeys(out var roots))
        foreach (var root in roots)
        {
            var keys = navigation.TryGetDescendantsKeys(root, out var descendants) ? new[] { root }.Concat(descendants) : [root];
            foreach (var key in keys)
            {
                ct.ThrowIfCancellationRequested();
                if (reference.UmbracoContext.Content is not { } cache || await cache.GetByIdAsync(key, false) is not { } page) continue;
                var cultures = page.Cultures.Count > 0 ? page.Cultures.Keys.Cast<string?>() : [null];
                foreach (var culture in cultures)
                foreach (var block in AppBlockContent.Flatten(AppBlockContent.Blocks(page, culture), culture)
                    .Where(block => block.Content.ContentType.Alias == ReportBlocks.Alias))
                {
                    var heading = block.Content.Value<string>("heading", culture: culture);
                    sources.Add(new(ReportBlocks.Name(page.Key, block.Content.Key),
                        $"{page.Name(culture)} / {(string.IsNullOrWhiteSpace(heading) ? "Report" : heading)}", culture));
                }
            }
        }
        return sources;
    }

    public async ValueTask<ReportDefinition?> Find(string name, CancellationToken ct = default)
    {
        if (!ReportBlocks.ParseName(name, out var pageKey, out var blockKey)) return null;
        if (await ReportBlocks.ResolveAsync(content, name) is not { } instance) return null;
        var block = instance.Block.Content;
        var declared = Declarations(instance.Page, block, instance.Culture, out var follower);
        if (declared is null) return null;
        var parameters = ReportParameterDeclarations.Specs(declared, new List<string>());
        // Choices come from a list of values for the report that shows the bar. A follower shows none, and a choice is a filter value,
        // not a permission, so it runs no list query.
        if (!follower && parameters is not null && !await AddChoicesAsync(declared, parameters, instance.Page, block, ct)) return null;
        var problems = new List<string>();
        var authored = await catalog.ReadBlockReportAsync(block.Key, property => block.GetProperty(property)?.GetValue(instance.Culture), problems, parameters);
        if (authored?.DataSource is null)
        {
            // A data source changed after the block was published, such as one naming a :REPORT. value nobody binds.
            if (problems.Count > 0) LogOnce(block.Key, instance.Page.Key, "unreadable", "answers no report: " + string.Join(" ", problems));
            return null;
        }
        var result = Copy(authored.Definition);
        // Only a report with parameters gets the site's zone, read on each request so a change applies at once.
        if (result.Parameters is { Count: > 0 }) result.TimeZone = zones?.SiteTimeZone?.Id;
        // A download-only report saves every row, as the definition nodes it replaces did.
        if (DownloadOnly(block, instance.Culture) && http?.HttpContext?.Request.RouteValues["format"] is string
            && http.HttpContext.Request.RouteValues["name"] is string requested && requested.Equals(name, StringComparison.OrdinalIgnoreCase))
            result.MaxRows = 0;
        var (openTarget, createTarget) = ReportFormTarget.Resolve(block, instance.Page, instance.Culture);
        var detail = openTarget?.Relationship is not null ? openTarget : createTarget;
        var relationship = detail?.Relationship;
        var reportLinkField = relationship?.LinkField;
        string? parentKey = null;
        if (relationship is not null) {
            if (formResources is null || http?.HttpContext is not { } request || detail?.Block is null || pages is null) return null;
            var form = await FormDefinition.ResolveAsync(detail.Page, detail.Block.ContentKey, formResources, dataCatalog, instance.Culture, plugins);
            if (form is null || await pages.VisitorAsync(instance.Page) is not { } caller) return null;
            var context = new FormExecutionContext(caller, detail.Page.Key, detail.Block.ContentKey, form.Revision, Parameters: DataSourceReportParameters.From(request));
            var resolved = await relationship.ResolveAsync(form, context, request.RequestServices, ct);
            if (resolved.Refusal is { Status: not 404 }) return null;
            parentKey = resolved.Scope?.Value;
            if (form.Resource is SqlDataSource sql && sql.FieldColumns.FirstOrDefault(c => c.Field == relationship.LinkField) is { } link
                && catalog.SourceColumns(authored.DataSource)?.Contains(link.Column, StringComparer.OrdinalIgnoreCase) == true)
                reportLinkField = link.Column;
        }
        await bindings.BindAsync(result, authored.DataSource, ct, pageKey, blockKey, reportLinkField, parentKey);
        result.SourceName = name;
        result.Authorization = BlockAuthorization(instance.Page, authored.DataSource);
        var culture = instance.Culture;
        if (block.Value<string>("heading", culture: culture) is { Length: > 0 } title) result.Title = title;
        if (block.Value<string>("initialState", culture: culture) is { Length: > 0 } state) result.DefaultState = StartingView(state, block.Key, instance.Page.Key);
        if (block.Value<int?>("pageSize", culture: culture) is > 0 and var size) {
            result.DefaultPageSize = size;
            if (result.DefaultState is not null) result.DefaultState.Page = new PageRequest { Index = 1, Size = size };
        }
        if (relationship is not null && parentKey is null) openTarget = createTarget = null;
        var returnTo = ReportFormTarget.ReturnAddress(instance.Page, instance.Culture, http?.HttpContext);
        var openRule = ReportLinkRule.Read(ReportLinkRule.Open, block, culture);
        if (openTarget is not null && openRule.Visibility != ReportLinkVisibility.Hidden)
        {
            var column = block.Value<string>("keyColumn", culture: culture);
            if (string.IsNullOrWhiteSpace(column))
            {
                if (MissingKeyColumnLogged.TryAdd(block.Key, true))
                    logger?.LogWarning("Report block {Block} on page {Page} has no record key column, so it offers no Open link.", block.Key, instance.Page.Key);
            }
            else if (await ShowsAsync(openRule, instance.Page, openTarget, instance.Culture, update: true, ct))
                result.EditLink = new ReportEditLink {
                    UrlTemplate = openTarget.Url(instance.Culture, http?.HttpContext, column, returnTo), Mode = openTarget.LinkMode,
                    Label = Label(block, "editLabel", culture),
                };
        }
        if (createTarget is not null && await ShowsAsync(ReportLinkRule.Read(ReportLinkRule.Create, block, culture), instance.Page, createTarget, instance.Culture, update: false, ct))
            result.CreateLink = new ReportCreateLink { Url = createTarget.Url(instance.Culture, http?.HttpContext, returnTo: returnTo), Mode = createTarget.LinkMode, Label = Label(block, "createLabel", culture) };
        // A paper report always renders for a person, so it is no action to offer someone anonymous.
        if (documents is not null && !CallerIsAnonymous && block.Value<IPublishedContent>("paperReport", culture: culture) is not null
            && block.Value<string>("keyColumn", culture: culture) is { Length: > 0 } printKey)
            AurorisNet.AppBlocks.InteractiveReports.InteractiveReportPrintLinks.AddPrintAction(result, printKey);
        return compiler.CompileManaged(name, result, managed);
    }
    /// <summary>Whether the block is a CSV button rather than a report.</summary>
    internal static bool DownloadOnly(IPublishedElement block, string? culture) => block.Value<bool>("downloadOnly", culture: culture);

    /// <summary>The raw Parameters block list of a block, as published.</summary>
    private static string? RawParameters(IPublishedElement block, string? culture) => block.GetProperty("parameters")?.GetSourceValue(culture)?.ToString();

    /// <summary>
    /// The block's parameter declarations: its own, or for a follower those of the report it names on the same page, without choices.
    /// Null when a follower's source is missing, has no parameters or follows another, which is logged once per block.
    /// </summary>
    private IReadOnlyList<ReportParameterDeclaration>? Declarations(IPublishedContent page, IPublishedElement block, string? culture, out bool follower)
    {
        follower = false;
        try
        {
            if (block.Value<string>("parameterSource", culture: culture)?.Trim() is not { Length: > 0 } follows) return ReportParameterDeclarations.Read(RawParameters(block, culture));
            follower = true;
            var source = Guid.TryParse(follows, out var key) ? AppBlockContent.Flatten(AppBlockContent.Blocks(page, culture), culture)
                .FirstOrDefault(item => item.ContentKey == key && item.Content.ContentType.Alias == ReportBlocks.Alias)?.Content : null;
            string? problem = null;
            IReadOnlyList<ReportParameterDeclaration> shared = [];
            if (source is null) problem = "the report it takes its parameters from is not on the page";
            else if (source.Value<string>("parameterSource", culture: culture)?.Trim() is { Length: > 0 }) problem = "the report it takes its parameters from follows another";
            else if ((shared = ReportParameterDeclarations.Read(RawParameters(source, culture))).Count == 0) problem = "the report it takes its parameters from has none";
            if (problem is null) return shared;
            LogOnce(block.Key, page.Key, "source", "answers no report: " + problem);
            return null;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            LogOnce(block.Key, page.Key, "declarations", "answers no report: its parameters do not read: " + error.Message);
            return null;
        }
    }

    /// <summary>
    /// Gives the report's text parameters their choices from their lists of values, as the caller may read them. A list over its limit
    /// is logged once per block and leaves a text input; a list that fails leaves no report, logged once per block.
    /// </summary>
    private async Task<bool> AddChoicesAsync(IReadOnlyList<ReportParameterDeclaration> declared, Dictionary<string, ReportParameterSpec> parameters,
        IPublishedContent page, IPublishedElement block, CancellationToken ct)
    {
        if (!declared.Any(parameter => parameter.ListOfValues.Length > 0)) return true;
        if (lists is null || http?.HttpContext is not { } request) return false;
        var context = new FormExecutionContext(request.User, page.Key, block.Key, "", Parameters: DataSourceReportParameters.From(request));
        var problem = await ReportParameterDeclarations.AddChoicesAsync(declared, parameters, lists, context,
            note => LogOnce(block.Key, page.Key, "limit:" + note, "shows a text input: " + note), ct);
        if (problem is null) return true;
        LogOnce(block.Key, page.Key, "list", "answers no report: " + problem);
        return false;
    }

    private void LogOnce(Guid block, Guid page, string reason, string problem)
    {
        if (ParametersLogged.TryAdd((block, reason), true))
            logger?.LogWarning("Report block {Block} on page {Page} {Problem}.", block, page, problem.TrimEnd('.'));
    }

    /// <summary>
    /// Whether this caller sees a link to the form page: the open link on each row (<paramref name="update"/>) or the create button.
    /// Hiding a link is a convenience, not a rule: the form refuses what its resource refuses whatever the report showed. The answer
    /// depends on who asks, so it is worked out for every request and never kept.
    /// </summary>
    private async Task<bool> ShowsAsync(ReportLinkRule rule, IPublishedContent page, ReportFormTarget target, string? culture, bool update, CancellationToken ct)
        => rule.Visibility switch {
            ReportLinkVisibility.Public => true,
            ReportLinkVisibility.Hidden => false,
            ReportLinkVisibility.Groups => await InGroupsAsync(rule, page, ct),
            _ => await FormPageAllowsAsync(target, culture, update, ct),
        };

    /// <summary>Whether the caller, as the report's page takes them, is in one of the rule's backoffice user groups or member groups.</summary>
    private async Task<bool> InGroupsAsync(ReportLinkRule rule, IPublishedContent page, CancellationToken ct)
    {
        if (!rule.HasGroups || pages is null || users is null || await pages.VisitorAsync(page) is not { } caller
            || await DataSourceQueries.ResolveReaderAsync(users, caller, ct) is not { IsAnonymous: false } user) return false;
        if (rule.UserGroups.Any(user.IsInPickedUserGroup)) return true;
        if (rule.MemberGroups.Length == 0 || memberGroups is null) return false;
        return (await MemberGroupNames.ResolveAsync(memberGroups, rule.MemberGroups)).Any(user.IsInMemberGroup);
    }

    /// <summary>
    /// Whether the form page would let this caller add a record, or change one when <paramref name="update"/>. The caller is who the
    /// form page takes them for, as the form's own endpoints do. When no form on the page resolves, or the services to ask are missing,
    /// the link stays, as it always did; with several forms, one that would allow it is enough.
    /// </summary>
    private async Task<bool> FormPageAllowsAsync(ReportFormTarget target, string? culture, bool update, CancellationToken ct)
    {
        if (formResources is null || pages is null) return true;
        var formPage = target.Page;
        var forms = new List<FormDefinition>();
        foreach (var block in AppBlockContent.Flatten(AppBlockContent.Blocks(formPage, culture), culture).Where(b => b.Content.ContentType.Alias == "appForm" && (target.Block is null || b.ContentKey == target.Block.ContentKey)))
        {
            if (await FormDefinition.ResolveAsync(formPage, block.ContentKey, formResources, dataCatalog, culture, plugins) is { } form) forms.Add(form);
        }
        if (forms.Count == 0) return target.Block is null;
        // The form page refuses this caller altogether, as its Public Access does someone not signed in.
        if (await pages.VisitorAsync(formPage) is not { } caller) return false;
        var parameters = FormRequestValues.Parameters(target.PageParameters(http?.HttpContext));
        foreach (var form in forms)
            if (await AllowsAsync(form, caller, parameters, update, ct)) return true;
        return false;
    }

    private async Task<bool> AllowsAsync(FormDefinition form, System.Security.Claims.ClaimsPrincipal caller, IReadOnlyDictionary<string, string> parameters, bool update, CancellationToken ct)
    {
        if (conditions is not null && !await conditions.AllowsPathAsync(form.Page, form.Block.ContentKey, caller, form.Culture, ct)) return false;
        if (form.ViewOnly || FormResourceAccess.Refusal(form.Resource, caller) is not null) return false;
        if (form.Resource is SqlDataSource source && (!(update ? source.Definition.AllowUpdate : source.Definition.AllowInsert) || !await source.MayWriteAsync(caller, ct))) return false;
        // A form class is asked through its Initialize, which the form page asks too and which must be safe to repeat, with the parameters
        // the new record would receive. For the create button, the new record it returns must allow
        // Create. That record says nothing about changing an existing one, which the class decides for each record as it loads, so the
        // open link shows to anyone Initialize answers at all: they reach the form, and loading the record then allows or refuses the
        // edit. A class that fails keeps the link, as the page then reports what happened.
        async Task<FormResult> Initialize()
        {
            var context = new FormExecutionContext(caller, form.Page.Key, form.Block.ContentKey, form.Revision, Parameters: parameters);
            if (form.Relationship is { } relationship) {
                if (http?.HttpContext is not { } request) return FormResult.Denied();
                var resolved = await relationship.ResolveAsync(form, context, request.RequestServices, ct);
                if (resolved.Refusal is not null) return resolved.Refusal;
                context = context with { ParentScope = resolved.Scope };
            }
            return await form.LoadAsync(null, context, ct);
        }
        try
        {
            Task<FormResult>? initial = null;
            Task<FormResult> Load() => initial ??= Initialize();
            // An Open link can lead to a readable record. Create needs permission on the form's initial record.
            if (!update && conditions is not null && await conditions.IsFormReadOnlyAsync(form, caller, async () => (await Load()).Record, ct)) return false;
            if (form.Resource is SqlDataSource) return true;
            var initialized = await Load();
            return update ? initialized.Status == 200 : initialized.Record?.Capabilities.Create == true;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger?.LogWarning(error, "Form resource {Resource} failed while a report decided whether to link to its form page.", form.Resource.Alias);
            return true;
        }
    }

    /// <summary>A link label as the engine takes it: none rather than blank, as a cleared text box may store, so the engine's default applies.</summary>
    private static string? Label(IPublishedElement block, string alias, string? culture)
        => block.Value<string>(alias, culture: culture) is { } label && !string.IsNullOrWhiteSpace(label) ? label : null;

    /// <summary>
    /// The block's starting view as its editor saved it. A value that does not read as a view leaves the report on its own
    /// default view instead of failing every request for it; it is logged once per block.
    /// </summary>
    private ReportState? StartingView(string state, Guid blockKey, Guid pageKey)
    {
        try { return JsonSerializer.Deserialize<ReportState>(state, IrJson.Options); }
        catch (JsonException error)
        {
            if (InvalidStartingViewLogged.TryAdd(blockKey, true))
                logger?.LogWarning("Report block {Block} on page {Page} has a starting view that is not valid, so the report opens on its default view: {Error}",
                    blockKey, pageKey, error.Message);
            return null;
        }
    }

    private static ReportDefinition Copy(ReportDefinition source) => JsonSerializer.Deserialize<ReportDefinition>(JsonSerializer.Serialize(source, IrJson.Options), IrJson.Options)!;
}
