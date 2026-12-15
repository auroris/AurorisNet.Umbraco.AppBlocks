using System.Text.Json;
using System.Text.RegularExpressions;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Setup;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Actions;
using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Entities;
using Umbraco.Cms.Core.Notifications;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Services.AuthorizationStatus;

namespace AurorisNet.AppBlocks.Procedures;

internal sealed record ProcedureUsage(Guid Key, string Name, string Operation, bool Trashed, bool Direct,
    int VersionId = 0, int PublishedVersionId = 0);
internal sealed record UsageReference(string P, string K);

/// <summary>The document is authoritative. The self-relation is a compact, rebuildable index.</summary>
internal sealed partial class ProcedureUsageService(IRelationService relations, IContentService content,
    IEntityService entities, IKeyValueService keys, ITrackedReferencesService tracked, IContentPermissionService permissions,
    IRuntimeState runtime, IContentTypeService types,
    IBackOfficeSecurityAccessor security, ContentPatcher patcher, ProcedureStore store)
{
    internal const string Alias = "appBlocksProcedureUsage";
    internal const string Seeded = "AppBlocks.Code.ProcedureUsagesSeeded";

    private IRelationType Type()
    {
        var type = relations.GetRelationTypeByAlias(Alias);
        if (type is null)
        {
            type = new RelationType("AppBlocks procedure usage", Alias, false, Constants.ObjectTypes.Document,
                Constants.ObjectTypes.Document, false);
            relations.Save(type);
        }
        if (type.ParentObjectType != Constants.ObjectTypes.Document || type.ChildObjectType != Constants.ObjectTypes.Document ||
            type.IsBidirectional || type is not IRelationTypeWithIsDependency { IsDependency: false })
            throw new InvalidOperationException("The AppBlocks procedure usage relation type has incompatible settings.");
        return type;
    }

    internal static IReadOnlyList<UsageReference> References(IContent node)
    {
        var found = new List<UsageReference>();
        foreach (var property in node.Properties.Where(p => p.Alias is "source" or "customStatements"))
        foreach (var text in property.Values.SelectMany(v => new[] { v.EditedValue, v.PublishedValue }).OfType<string>())
        {
            if (property.Alias == "source") Add(text, "Retrieval", SqlUse.RowSource);
            else foreach (var (operation, statement) in Sections(text)) Add(statement, operation, SqlUse.Statement);
        }
        return found.DistinctBy(r => (r.P.ToUpperInvariant(), r.K)).ToArray();

        void Add(string? text, string operation, SqlUse use)
        {
            if (ProcedureCallSpec.Parse(text, use, []) is { } call) found.Add(new(call.Name, operation));
        }
    }

    private static IEnumerable<(string Operation, string Statement)> Sections(string text)
    {
        var matches = SectionHeader().Matches(text).Cast<Match>().ToArray();
        for (var i = 0; i < matches.Length; i++)
        {
            var m = matches[i];
            var end = i + 1 < matches.Length ? matches[i + 1].Index : text.Length;
            yield return (m.Groups[1].Value.ToLowerInvariant() switch {
                "insert" => "Insert", "update" => "Update", _ => "Delete"
            }, text[(m.Index + m.Length)..end]);
        }
    }

    [GeneratedRegex(@"(?im)^\s*--\s*(insert|update|delete)\s*\r?$")]
    private static partial Regex SectionHeader();
    [GeneratedRegex(@"(?i)^(\s*PROCEDURE\s+)([A-Za-z][A-Za-z0-9_]*)\b")]
    private static partial Regex CallHeader();

    internal static string? RewriteText(string? text, bool sections, string oldName, string newName)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var result = sections ? RewriteSections(text) : RewriteCall(text);
        return result == text ? null : result;

        string RewriteCall(string value)
        {
            if (ProcedureCallSpec.Parse(value, sections ? SqlUse.Statement : SqlUse.RowSource, []) is not { } spec ||
                !spec.Name.Equals(oldName, StringComparison.OrdinalIgnoreCase)) return value;
            return CallHeader().Replace(value, m => m.Groups[1].Value + newName, 1);
        }
        string RewriteSections(string value)
        {
            var matches = SectionHeader().Matches(value).Cast<Match>().ToArray();
            var result = value;
            for (var i = matches.Length - 1; i >= 0; i--)
            {
                var start = matches[i].Index + matches[i].Length;
                var end = i + 1 < matches.Length ? matches[i + 1].Index : value.Length;
                result = result[..start] + RewriteCall(value[start..end]) + result[end..];
            }
            return result;
        }
    }

    private void Reconcile(IContent node)
    {
        var type = Type();
        var existing = relations.GetByParentAndChildId(node.Id, node.Id, type);
        var refs = node.ContentType.Alias == "sqlDataSource" ? References(node) : [];
        if (refs.Count == 0)
        {
            if (existing is not null) relations.Delete(existing);
            return;
        }
        var comment = JsonSerializer.Serialize(new { u = refs.Select(r => new { p = r.P, k = r.K }) });
        if (comment.Length > 1000) comment = "{\"more\":true}";
        if (existing?.Comment == comment) return;
        var relation = existing ?? new Relation(node.Id, node.Id, type);
        relation.Comment = comment;
        relations.Save(relation);
    }

    internal void Sync(IEnumerable<IContent> nodes)
    {
        foreach (var node in nodes.Where(n => n.ContentType.Alias == "sqlDataSource"))
            if (content.GetById(node.Id) is { } current) Reconcile(current);
    }

    internal Task RebuildAsync(CancellationToken ct)
    {
        var type = Type();
        keys.SetValue(Seeded, "0");
        var existing = new List<IRelation>();
        for (var page = 0; ; page++)
        {
            var batch = relations.GetPagedByRelationTypeId(type.Id, page, 100, out var total).ToArray();
            existing.AddRange(batch);
            if (batch.Length == 0 || (page + 1L) * 100 >= total) break;
        }
        // Reconcile indexed nodes first, including nodes that were removed or changed content type.
        foreach (var relation in existing)
        {
            ct.ThrowIfCancellationRequested();
            if (relation.ParentId == relation.ChildId && content.GetById(relation.ParentId) is { } node) Reconcile(node);
            else relations.Delete(relation);
        }
        foreach (var node in SqlDataSources(ct)) Reconcile(node);
        keys.SetValue(Seeded, "1");
        return Task.CompletedTask;
    }

    private IEnumerable<IContent> SqlDataSources(CancellationToken ct)
        => Documents(ct, alias => alias.Equals(DataSourceSchema.SqlAlias, StringComparison.OrdinalIgnoreCase));

    private IEnumerable<IContent> Documents(CancellationToken ct, Func<string, bool> includeType)
    {
        for (var page = 0; ; page++)
        {
            var batch = entities.GetPagedDescendants(UmbracoObjectTypes.Document, page, 100, out var total, includeTrashed: true).ToArray();
            foreach (var entity in batch)
            {
                ct.ThrowIfCancellationRequested();
                if (entity is IDocumentEntitySlim doc && !includeType(doc.ContentTypeAlias)) continue;
                if (content.GetById(entity.Key) is { } node && includeType(node.ContentType.Alias)) yield return node;
            }
            if (batch.Length == 0 || (page + 1L) * 100 >= total) yield break;
        }
    }

    private IEnumerable<IContent> Indexed(CancellationToken ct)
    {
        var type = Type();
        if (keys.GetValue(Seeded) != "1")
        {
            foreach (var node in SqlDataSources(ct).Where(n => References(n).Count > 0))
                yield return node;
            yield break;
        }
        for (var page = 0; ; page++)
        {
            var batch = relations.GetPagedByRelationTypeId(type.Id, page, 100, out var total).ToArray();
            foreach (var relation in batch)
            {
                ct.ThrowIfCancellationRequested();
                if (relation.ParentId == relation.ChildId && content.GetById(relation.ParentId) is { } node) yield return node;
            }
            if (batch.Length == 0 || (page + 1L) * 100 >= total) yield break;
        }
    }

    private async Task<bool> Accessible(IContent node, bool write, bool publish = false)
    {
        if (security.BackOfficeSecurity?.CurrentUser is not { } user) return false;
        foreach (var permission in write
            ? publish ? new[] { ActionBrowse.ActionLetter, ActionUpdate.ActionLetter, ActionPublish.ActionLetter }
                : [ActionBrowse.ActionLetter, ActionUpdate.ActionLetter] : [ActionBrowse.ActionLetter])
            if (await permissions.AuthorizeAccessAsync(user, node.Key, permission) != ContentAuthorizationStatus.Success) return false;
        return true;
    }

    internal bool Referenced(string name, CancellationToken ct)
        => SqlDataSources(ct).Any(n => References(n).Any(r => r.P.Equals(name, StringComparison.OrdinalIgnoreCase)));

    internal async Task<IReadOnlyList<ProcedureUsage>> FindAsync(string name, CancellationToken ct)
    {
        var result = new List<ProcedureUsage>();
        var restricted = new HashSet<Guid>();
        var sources = new List<IContent>();
        var checkedPairs = new HashSet<(Guid Owner, Guid Source)>();
        foreach (var node in Indexed(ct))
        {
            var refs = References(node).Where(r => r.P.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (refs.Length == 0) continue;
            sources.Add(node);
            if (!await Accessible(node, false)) restricted.Add(node.Key);
            else foreach (var reference in refs) result.Add(new(node.Key, node.Name ?? "Untitled", reference.K, node.Trashed,
                true, node.VersionId, node.PublishedVersionId));
            for (var skip = 0; ; skip += 100)
            {
                var attempt = await tracked.GetPagedRelationsForItemAsync(node.Key, UmbracoObjectTypes.Document, skip, 100, false);
                if (!attempt.Success) break;
                var page = attempt.Result;
                foreach (var item in page.Items)
                {
                    ct.ThrowIfCancellationRequested();
                    if (item.NodeKey == node.Key || !checkedPairs.Add((item.NodeKey, node.Key))
                        || content.GetById(item.NodeKey) is not { } owner) continue;
                    var operations = IndirectOperations(owner, node).ToArray();
                    if (operations.Length == 0) continue;
                    if (!await Accessible(owner, false)) { restricted.Add(owner.Key); continue; }
                    foreach (var operation in operations)
                        result.Add(new(owner.Key, owner.Name ?? "Untitled", operation, owner.Trashed, false));
                }
                if (page.Items.Count() < 100 || skip + 100 >= page.Total) break;
            }
        }
        // Form resources can select a data source by alias, without an Umbraco picker relation.
        if (sources.Count > 0)
        {
            var candidateTypes = types.GetAll()
                .Where(t => !t.Alias.Equals(DataSourceSchema.SqlAlias, StringComparison.OrdinalIgnoreCase)
                    && t.CompositionPropertyTypes.Any(p => p.Alias == "dataSource" || BlockDefinitionKeys.IsBlockEditor(p.PropertyEditorAlias)))
                .Select(t => t.Alias).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (candidateTypes.Count > 0)
            {
                foreach (var owner in Documents(ct, candidateTypes.Contains))
                {
                    foreach (var source in sources)
                    {
                        if (!checkedPairs.Add((owner.Key, source.Key))) continue;
                        var operations = IndirectOperations(owner, source).ToArray();
                        if (operations.Length == 0) continue;
                        if (!await Accessible(owner, false)) { restricted.Add(owner.Key); continue; }
                        foreach (var operation in operations)
                            result.Add(new(owner.Key, owner.Name ?? "Untitled", operation, owner.Trashed, false));
                    }
                }
            }
        }
        if (restricted.Count > 0) result.Add(new(Guid.Empty, $"{restricted.Count} restricted document(s)", "Restricted", false, true));
        return result.Distinct().ToArray();
    }

    private IEnumerable<string> IndirectOperations(IContent owner, IContent source)
    {
        var alias = source.GetValue<string>("alias");
        bool Matches(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            if (AppBlockValues.DocumentKey(value.Trim()) == source.Key) return true;
            return !string.IsNullOrWhiteSpace(alias) && value.Trim().Equals(alias, StringComparison.OrdinalIgnoreCase);
        }
        foreach (var property in owner.Properties)
        foreach (var value in property.Values.SelectMany(v => new[] { v.EditedValue, v.PublishedValue }).OfType<string>().Distinct())
        {
            if (property.Alias == "dataSource" && Matches(value))
            {
                yield return owner.ContentType.Alias switch {
                    "apiEndpoint" => "API endpoint", "listOfValues" => "List", "appReport" or "reportDefinition" => "Report", _ => "Data source"
                };
                continue;
            }
            if (value.Length == 0 || !BlockDefinitionKeys.IsBlockEditor(property.PropertyType.PropertyEditorAlias)) continue;
            IReadOnlyList<Umbraco.Cms.Core.Models.Blocks.BlockValue> blocks;
            try { blocks = BlockValueSets.Read(value, types); }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { continue; }
            foreach (var block in blocks.SelectMany(b => b.ContentData))
            {
                if (block.ContentTypeKey == BlockDefinitionKeys.Key("appForm"))
                {
                    var formInterface = BlockValueSets.Text(block, "formInterface");
                    if (string.IsNullOrWhiteSpace(formInterface)) continue;
                    string resource;
                    try { resource = BlockValueSets.Parse(formInterface).ContentData.Select(b => BlockValueSets.Text(b, "resource")).FirstOrDefault() ?? ""; }
                    catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { continue; }
                    if (Matches(resource)) yield return string.IsNullOrWhiteSpace(BlockValueSets.Text(block, "parentForm")) ? "Form" : "Detail form";
                }
                if (block.ContentTypeKey == BlockDefinitionKeys.Key("appTabular") &&
                    (Matches(BlockValueSets.Text(block, "dataSource")) || Matches(BlockValueSets.Text(block, "ownerResource"))))
                    yield return "Tabular rows";
            }
        }
    }

    internal async Task RewriteAsync(string oldName, string newName, IReadOnlyList<ProcedureUsage>? preview, CancellationToken ct)
    {
        var user = security.BackOfficeSecurity?.CurrentUser ?? throw new UnauthorizedAccessException();
        // The index may be incomplete after an interrupted rebuild. Check the documents themselves.
        var nodes = SqlDataSources(ct).Where(n =>
            References(n).Any(r => r.P.Equals(oldName, StringComparison.OrdinalIgnoreCase))).ToArray();
        var schedules = content.GetContentSchedulesByKeys(nodes.Select(n => n.Key).ToArray());
        foreach (var node in nodes)
        {
            ct.ThrowIfCancellationRequested();
            if (preview?.Any(u => u.Direct && u.Key == node.Key && u.VersionId == node.VersionId
                && u.PublishedVersionId == node.PublishedVersionId) != true)
                throw new ProcedureConflictException("A referencing document changed. Refresh Used by and retry the rename.");
            if (schedules.TryGetValue(node.Key, out var scheduled) && scheduled.Any())
                throw new InvalidOperationException($"A referencing document has scheduled changes: {node.Key}.");
            if (node.Trashed || !await Accessible(node, true, node.Published))
                throw new UnauthorizedAccessException($"A referencing document cannot be updated: {node.Key}.");
            var cultures = node.Properties.SelectMany(p => p.Values).Select(v => v.Culture).OfType<string>().ToHashSet();
            if (cultures.Count > 0 && await permissions.AuthorizeCultureAccessAsync(user, cultures) != ContentAuthorizationStatus.Success)
                throw new UnauthorizedAccessException($"A referencing document's cultures cannot be updated: {node.Key}.");
        }
        foreach (var node in nodes)
        {
            ct.ThrowIfCancellationRequested();
            var current = content.GetById(node.Key) ?? throw new InvalidOperationException("A referencing document was removed.");
            if (current.VersionId != node.VersionId) throw new InvalidOperationException("A referencing document changed. Retry the rewrite.");
            patcher.PatchValues(current, new Dictionary<string, Func<string?, string?>> {
                ["source"] = s => RewriteText(s, false, oldName, newName),
                ["customStatements"] = s => RewriteText(s, true, oldName, newName)
            }, user.Id);
            if (content.GetById(node.Key) is { } refreshed) Reconcile(refreshed);
        }
    }

    internal Task<IEnumerable<string>> ProblemsAsync(CancellationToken ct)
    {
        var entries = store.Read().Entries.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        IEnumerable<string> problems = Indexed(ct).Where(n => !n.Trashed).SelectMany(n => References(n)
            .Where(r => !entries.Contains(r.P)).Select(r => $"{n.Name} ({n.Key}) references missing procedure {r.P}.")).ToArray();
        return Task.FromResult(problems);
    }

    internal void Start()
    {
        if (runtime.Level != RuntimeLevel.Run) return;
        Type();
        if (keys.GetValue(Seeded) != "1") RebuildAsync(CancellationToken.None).GetAwaiter().GetResult();
    }
}

internal sealed class ProcedureUsageNotifications(ProcedureUsageService usage) :
    INotificationHandler<ContentSavedNotification>, INotificationHandler<ContentPublishedNotification>,
    INotificationHandler<ContentUnpublishedNotification>, INotificationHandler<ContentMovedNotification>,
    INotificationHandler<ContentMovedToRecycleBinNotification>,
    INotificationHandler<UmbracoApplicationStartedNotification>
{
    public void Handle(ContentSavedNotification n) => usage.Sync(n.SavedEntities);
    public void Handle(ContentPublishedNotification n) => usage.Sync(n.PublishedEntities);
    public void Handle(ContentUnpublishedNotification n) => usage.Sync(n.UnpublishedEntities);
    public void Handle(ContentMovedNotification n) => usage.Sync(n.MoveInfoCollection.Select(m => m.Entity));
    public void Handle(ContentMovedToRecycleBinNotification n) => usage.Sync(n.MoveInfoCollection.Select(m => m.Entity));
    public void Handle(UmbracoApplicationStartedNotification n)
    {
        if (n.IsRestarting) return;
        usage.Start();
    }
}

internal static class ProcedureUsageRegistration
{
    internal static IUmbracoBuilder AddProcedureUsages(this IUmbracoBuilder builder)
    {
        builder.Services.AddScoped<ProcedureUsageService>();
        builder.AddNotificationHandler<ContentSavedNotification, ProcedureUsageNotifications>();
        builder.AddNotificationHandler<ContentPublishedNotification, ProcedureUsageNotifications>();
        builder.AddNotificationHandler<ContentUnpublishedNotification, ProcedureUsageNotifications>();
        builder.AddNotificationHandler<ContentMovedNotification, ProcedureUsageNotifications>();
        builder.AddNotificationHandler<ContentMovedToRecycleBinNotification, ProcedureUsageNotifications>();
        builder.AddNotificationHandler<UmbracoApplicationStartedNotification, ProcedureUsageNotifications>();
        return builder;
    }
}
