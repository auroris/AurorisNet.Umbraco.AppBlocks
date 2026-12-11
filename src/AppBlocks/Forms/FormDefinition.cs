using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using Umbraco.Cms.Core.Models.Blocks;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Extensions;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.DataSources;

namespace AurorisNet.AppBlocks.Forms;

public sealed record FormDefinition(IPublishedContent Page, BlockGridItem Block, IPublishedElement Interface,
    IFormResource Resource, IReadOnlyList<BlockGridItem> Fields)
{
    public static string Anchor(Guid blockKey) => $"app-form-{blockKey:N}";
    public string ListsRevision { get; init; } = "";
    public string? Culture { get; init; }
    /// <summary>The published blocks of this type inside the form that Security allows for this caller.</summary>
    public IReadOnlyList<BlockGridItem> BlocksOf(string alias) => AppBlockContent.Flatten(Block.Areas.SelectMany(area => area), Culture)
        .Where(item => item.Content.ContentType.Alias == alias && Includes(item)).ToArray();
    private FormResourceRegistry? Registry { get; init; }
    /// <summary>Whether any submission gate protects this form with its current security conditions applied.</summary>
    public bool IsSubmissionGuarded => Registry?.IsGuarded(this) == true;
    private IReadOnlySet<string> QueryBlockAliases { get; init; } = FrozenSet<string>.Empty;
    /// <summary>The registered field blocks by alias, which answer for the fields they bind.</summary>
    private IReadOnlyDictionary<string, IAppFieldBlock> FieldBlocks { get; init; } = FrozenDictionary<string, IAppFieldBlock>.Empty;
    /// <summary>The registered block that renders a field block of this form, or null when none is registered for its alias.</summary>
    internal IAppFieldBlock? FieldBlockOf(BlockGridItem block) => FieldBlocks.GetValueOrDefault(block.Content.ContentType.Alias);
    public string Revision => $"{Page.UpdateDate.Ticks}:{Culture}{ListsRevision}:{Resource.ContractVersion}";
    public IReadOnlyList<FieldRule> Rules { get; init; } = [];
    private IReadOnlyList<BlockGridItem>? allFields;
    internal IReadOnlyList<BlockGridItem> AllFields { get => allFields ?? Fields; init => allFields = value; }
    private IReadOnlyList<FieldRule>? allRules;
    internal IReadOnlyList<FieldRule> AllRules { get => allRules ?? Rules; init => allRules = value; }
    internal IReadOnlySet<Guid> DeniedBlocks { get; init; } = FrozenSet<Guid>.Empty;
    internal IReadOnlySet<Guid> InvisibleBlocks { get; init; } = FrozenSet<Guid>.Empty;
    internal IReadOnlySet<string> ExcludedFields { get; init; } = FrozenSet<string>.Empty;
    internal IReadOnlyList<BlockGridItem> Ancestors { get; init; } = [];
    internal IReadOnlySet<Guid> ReadOnlyBlocks { get; init; } = FrozenSet<Guid>.Empty;
    /// <summary>The field keys this caller cannot change under the published block conditions.</summary>
    public IReadOnlySet<string> ReadOnlyFields { get; internal init; } = FrozenSet<string>.Empty;
    /// <summary>Whether Security omitted or a Read Only condition locked this block (or an enclosing block) for this caller and record.</summary>
    public bool IsReadOnly(BlockGridItem item) => IsReadOnly(item.ContentKey);
    /// <summary>Whether Security omitted or a Read Only condition locked the block <paramref name="blockKey"/>.</summary>
    public bool IsReadOnly(Guid blockKey) => DeniedBlocks.Contains(blockKey) || ReadOnlyBlocks.Contains(blockKey);
    /// <summary>Whether Security omitted or a Read Only condition locked the field <paramref name="field"/>.</summary>
    internal bool IsFieldReadOnly(string field) => ExcludedFields.Contains(field) || ReadOnlyFields.Contains(field);
    /// <summary>Whether a field block on this form can accept submitted changes for this caller and record.</summary>
    internal bool CanWrite(BlockGridItem block)
        => Includes(block) && !IsReadOnly(block)
            && FieldBlockOf(block)?.Writes != false
            && !block.Content.Value<bool>("readOnly")
            && (block.Content.Value<string>("field") is not { } field || !IsFieldReadOnly(field));
    public IEnumerable<FieldRule> ClientRules => Rules.Where(rule => rule.Conditions.All(c => !ExcludedFields.Contains(c.Field) && !ExcludedFields.Contains(c.OtherField)));
    public bool Includes(BlockGridItem item) => !DeniedBlocks.Contains(item.ContentKey);
    public bool IsVisible(BlockGridItem item) => !InvisibleBlocks.Contains(item.ContentKey);
    public FormRelationship? Relationship { get; init; }
    public bool ViewOnly => IsReadOnly(Block) || Interface.Value<bool>("viewOnly");
    /// <summary>When true and a return page is configured, creating a new record redirects to the return page with the created record's key parameter.</summary>
    public bool ReturnWithKey => Interface.Value<bool>("returnWithKey") && Interface.Value<IPublishedContent>("returnPage") is not null;
    public string KeyParameter => ReadKeyParameter(Interface, Relationship is not null);
    public static string ReadKeyParameter(IPublishedElement? formInterface, bool detail = false)
        => formInterface?.Value<string>("keyParameter") is { Length: > 0 } key ? key : detail ? "detailId" : "id";
    public static string KeyParameterFor(BlockGridItem form) => ReadKeyParameter(form.Content.Value<BlockListItem>("formInterface")?.Content,
        !string.IsNullOrWhiteSpace(form.Content.Value<string>("parentForm")));

    /// <summary>Field defaults, lists of values and child blocks that use the page query while Razor renders them.</summary>
    public bool RendersQueryValues => Fields.Any(item =>
        !string.IsNullOrWhiteSpace(item.Content.Value<string>("listOfValues"))
        || item.Content.Value<string>(AppBlockField.DefaultValueAlias)?.TrimStart().StartsWith(':') == true)
        || BlockConditions.VariesByRequest(Block) || Ancestors.Any(BlockConditions.VariesByRequest)
        || AppBlockContent.Flatten(Block.Areas.SelectMany(area => area), Culture).Any(item =>
            QueryBlockAliases.Contains(item.Content.ContentType.Alias) || BlockConditions.VariesByRequest(item));

    /// <summary>Where Save and Cancel return to: the Form interface's return page, or the site's root under <paramref name="pathBase"/>.</summary>
    public string ReturnUrl(PathString pathBase) => Interface.Value<IPublishedContent>("returnPage")?.Url() ?? pathBase + "/";
    /// <summary>
    /// The form block <paramref name="key"/> of a page with the resource its Form Interface names: a registered C# class or a published
    /// data source, the class first when both have the alias. Null when the form does not resolve, including when it holds another form
    /// or a block that must stand alone. A published form also requires its saved controls to be available in the grid
    /// and the plugins that implement them to be installed. Omitting <paramref name="plugins"/> uses this scope's registrations.
    /// </summary>
    public static async Task<FormDefinition?> ResolveAsync(IPublishedContent page, Guid key, FormResourceRegistry resources, PublishedDataCatalog? definitions = null, string? culture = null,
        IEnumerable<IAppBlockPlugin>? plugins = null, Action<string>? reportProblem = null)
    {
        FormDefinition? Invalid(string reason, bool log = true)
        {
            if (log) resources.LogResolution(page.Key, key, page.UpdateDate, reason);
            reportProblem?.Invoke(reason);
            return null;
        }
        var blocks = AppBlockContent.Blocks(page, culture);
        var forms = AppBlockContent.Flatten(blocks, culture)
            .Where(b => b.Content.ContentType.Alias == "appForm").ToArray();
        var matches = forms.Where(b => b.ContentKey == key).ToArray();
        if (matches.Length != 1) return Invalid($"Expected one matching form block and found {matches.Length}.", log: matches.Length > 0);
        var block = matches[0];
        var configuration = block.Content.Value<BlockListItem>("formInterface")?.Content;
        if (configuration?.Value<string>("resource") is not { Length: > 0 } alias) return Invalid("Select a form class or data source for the form interface.");
        if (await resources.FindAsync(alias) is not { } resource) return Invalid($"No form class or published data source matches '{alias}'.");
        var installedPlugins = (plugins ?? resources.InstalledPlugins).ToArray();
        var path = AppBlockContent.PathTo(blocks, key, culture)!;
        var children = AppBlockContent.Flatten(block.Areas.SelectMany(a => a), culture).ToArray();
        var standaloneBlocks = installedPlugins.Where(p => !p.CanNestInForm).Select(p => p.Alias).ToHashSet(StringComparer.Ordinal);
        if (children.FirstOrDefault(b => b.Content.ContentType.Alias == "appForm" || standaloneBlocks.Contains(b.Content.ContentType.Alias)) is { } nested)
            return Invalid($"The form contains a {nested.Content.ContentType.Alias} block that must stand alone.");
        if (resources.Blocks.Problem(page, path, culture, installedPlugins) is { } compositionProblem)
            return Invalid(compositionProblem);
        var fieldBlocks = installedPlugins.OfType<IAppFieldBlock>().DistinctBy(plugin => plugin.Alias).ToFrozenDictionary(plugin => plugin.Alias, StringComparer.Ordinal);
        var fields = children.Where(b => fieldBlocks.ContainsKey(b.Content.ContentType.Alias)).ToArray();
        var bindings = fields.Select(f => f.Content.Value<string>("field") ?? "").ToArray();
        if (bindings.GroupBy(b => b, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } duplicate) return Invalid($"Field {duplicate.Key} is bound more than once.");
        if (bindings.FirstOrDefault(binding => !resource.Fields.Any(f => f.Key == binding)) is { } missing) return Invalid($"The form selects '{alias}', which has no field '{missing}'.");
        if (fields.Any(f => !fieldBlocks[f.Content.ContentType.Alias].Accepts(resource.Fields.First(r => r.Key == f.Content.Value<string>("field")),
            AppBlockSettings.Of(f.Content)))) return Invalid($"A field block is incompatible with its field on '{alias}'.");
        var selected = fields.Where(f => fieldBlocks[f.Content.ContentType.Alias].OffersChoices).Select(f => f.Content.Value<string>("listOfValues")).Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();
        if (selected.Length > 0 && definitions is not null) await definitions.LoadAsync();
        var lists = selected.Select(s => definitions?.FindList(s)).ToArray();
        var missingList = Array.FindIndex(lists, list => list is null);
        if (missingList >= 0) return Invalid($"List of values {selected[missingList]} is unavailable.");
        var rules = FieldRule.Published(block.Content, resource.Fields);
        if (FieldRule.Problems(rules, bindings).FirstOrDefault() is { } problem) return Invalid(problem);
        return new(page, block, configuration, resource, fields) { Ancestors = path.SkipLast(1).ToArray(),
            Registry = resources, Rules = rules, Relationship = FormRelationship.Read(block.Content, page, culture), Culture = culture, FieldBlocks = fieldBlocks, QueryBlockAliases = installedPlugins.Where(plugin => plugin.RendersQueryValues).Select(plugin => plugin.Alias).ToFrozenSet(StringComparer.Ordinal), ListsRevision = string.Concat(lists.Select(list => ":" + list!.Key + ":" + list.DataSource.ComputeFingerprint() + ":" + list.DisplayColumn + ":" + list.ValueColumn + ":" + list.MaximumRows)) };
    }

    public async Task<FormResult> LoadAsync(string? key, FormExecutionContext context, CancellationToken ct)
    {
        var result = key is null ? await Resource.InitializeAsync(context, ct) : await Resource.LoadAsync(key, context, ct);
        if (context.ParentScope is not { } scope || result.Record is not { } record) return result;
        if (key is not null) {
            if (Resource is SqlDataSource) return result; // SQL checks the stored row before its Load hook.
            return record.Values.TryGetValue(scope.Field, out var value) && Convert.ToString(value, CultureInfo.InvariantCulture) == scope.Value ? result : FormResult.Missing();
        }
        var values = new Dictionary<string, object?>(record.Values) { [scope.Field] = scope.Value };
        return result with { Record = record with { Values = values } };
    }

    internal bool HasAccessRule(string field) => Rules.Any(rule => rule.Field == field && rule.Action is "Show" or "Hide" or "Make read only");

    public Dictionary<string, string[]> Validate(JsonElement input, bool creating) => Validate(input, creating, null);

    internal Dictionary<string, string[]> Validate(JsonElement input, bool creating, IReadOnlyDictionary<string, object?>? stored, bool checkValues = true)
    {
        var errors = new Dictionary<string, string[]>();
        if (input.ValueKind != JsonValueKind.Object) { errors[""] = [VisitorText.Text["formObject", "Form values must be an object."]]; return errors; }
        var bindings = Fields.ToDictionary(f => f.Content.Value<string>("field")!, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in input.EnumerateObject()) {
            if (!seen.Add(property.Name)) { errors[property.Name] = [VisitorText.Text["duplicateField", "Duplicate field."]]; continue; }
            var field = Resource.Fields.FirstOrDefault(f => f.Key == property.Name);
            if (field is null || !bindings.TryGetValue(property.Name, out var block) || field.ReadOnly || !CanWrite(block)) {
                errors[property.Name] = [VisitorText.Text["fieldLocked", "This field cannot be changed through this form."]]; continue;
            }
            if (!checkValues) continue;
            var value = property.Value;
            if (stored?.TryGetValue(field.Key, out var previous) == true && FieldValues.Unchanged(value, previous)) continue;
            var fieldBlock = FieldBlockOf(block);
            var settings = AppBlockSettings.Of(block.Content);
            if (fieldBlock?.Check(value) is { } refusal) {
                errors[field.Key] = [refusal]; continue;
            }
            var multiple = fieldBlock?.StoresMultipleValues(settings) == true;
            IReadOnlyList<string> selected = [];
            if (multiple && value.ValueKind == JsonValueKind.String && !ShuttleValue.TryParse(value.GetString(), out selected)) {
                errors[field.Key] = [VisitorText.Text["fieldCsv", "Use a single line of CSV with unique, non-empty values."]]; continue;
            }
            var empty = value.ValueKind == JsonValueKind.Null || value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString());
            if (empty) {
                if (field.Required || block.Content.Value<bool>("required") && !HasAccessRule(field.Key)) errors[field.Key] = [VisitorText.Text["fieldRequired", "A value is required."]];
                continue;
            }
            var valid = field.Kind switch {
                "number" => Number(value, out _),
                "checkbox" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                "date" => value.ValueKind == JsonValueKind.String && DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
                "time" => value.ValueKind == JsonValueKind.String && TimeOnly.TryParse(value.GetString(), CultureInfo.InvariantCulture, out _),
                "datetime" => value.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
                _ => value.ValueKind == JsonValueKind.String,
            };
            if (!valid) { errors[field.Key] = [VisitorText.Text["fieldInvalid", "Enter a valid value."]]; continue; }
            if (value.ValueKind == JsonValueKind.String && field.MaxLength is { } max && value.GetString()!.Length > max) errors[field.Key] = [VisitorText.Format("fieldLength", "Use at most {0} characters.", max)];
            if (field.Kind == "number" && Number(value, out var numeric)
                && (field.Minimum is { } min && numeric < min || field.Maximum is { } upper && numeric > upper)) errors[field.Key] = [VisitorText.Text["fieldRange", "The number is outside the allowed range."]];
            if (field.Choices is null || fieldBlock?.AllowsFreeText(settings) == true) continue;
            if (multiple) {
                if (selected.Any(item => !field.Choices.Any(choice => choice.Value == item))) errors[field.Key] = [VisitorText.Text["fieldChoices", "Select available choices."]];
            }
            else if (value.ValueKind != JsonValueKind.String || !field.Choices.Any(choice => choice.Value == value.GetString())) errors[field.Key] = [VisitorText.Text["fieldChoice", "Select an available choice."]];
        }
        if (creating) {
            foreach (var field in Resource.Fields.Where(f => !f.HasServerDefault && !f.ReadOnly && !IsFieldReadOnly(f.Key)))
                if ((field.Required || bindings.TryGetValue(field.Key, out var block) && block.Content.Value<bool>("required") && !HasAccessRule(field.Key))
                    && field.Key != Relationship?.LinkField && !input.TryGetProperty(field.Key, out _)) errors[field.Key] = [VisitorText.Text["fieldRequired", "A value is required."]];
        }
        return errors;
    }

    private static bool Number(JsonElement value, out decimal number)
    {
        number = 0;
        return value.ValueKind == JsonValueKind.Number ? value.TryGetDecimal(out number)
            : value.ValueKind == JsonValueKind.String && decimal.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number);
    }
    /// <summary>The record with only this form's displayed fields and capabilities.</summary>
    public FormRecord Project(FormRecord record)
    {
        var fields = Fields.Select(f => f.Content.Value<string>("field")!).ToHashSet(StringComparer.Ordinal);
        var readOnly = ReadOnlyFields.Where(fields.Contains).ToArray();
        return record with {
            Values = record.Values.Where(p => fields.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value),
            Capabilities = ViewOnly ? new() : record.Capabilities,
            ReadOnlyFields = readOnly.Length > 0 ? readOnly : null,
        };
    }

}
