using AurorisNet.AppBlocks.Blocks;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;

namespace AurorisNet.AppBlocks.Forms;

public sealed record FormChoice(string Value, string Label);
public sealed record FormField(string Key, string Label, string Kind, bool Required = false,
    bool ReadOnly = false, int? MaxLength = null, decimal? Minimum = null, decimal? Maximum = null,
    IReadOnlyList<FormChoice>? Choices = null, bool HasServerDefault = false);
/// <summary>An action offered before an individual form record has been loaded.</summary>
public enum FormEntryAction { Create, Open, Lookup }

public sealed record FormCapabilities(bool Create = false, bool Update = false, bool Delete = false);
/// <param name="Checksum">
/// Null for last-save-wins. A value is the checksum of the row's values as the caller read them, and opts into conflict
/// detection: the resource compares it with the current row atomically with each update or delete and refuses a stale change.
/// </param>
public sealed record FormRecord(string? Key, string? Checksum, IReadOnlyDictionary<string, object?> Values, FormCapabilities Capabilities)
{
    /// <summary>Visible field keys locked by the published form's Read Only conditions for this record.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? ReadOnlyFields { get; init; }
}
/// <param name="Member">
/// Who is calling, never null: authenticated Umbraco Member and/or backoffice User identities, or on a page with no Public Access an
/// unauthenticated principal for an anonymous visitor. Resources decide which of them, and which groups, may perform each operation;
/// a resource with no check is public on an unprotected page.
/// </param>
/// <param name="Parameters">
/// The query parameters of the form request, which data sources bind as <c>:PARAM.name</c>. They come from the
/// browser like any other input, so a resource may filter or default with them but must never authorize with them.
/// </param>
public sealed record FormExecutionContext(ClaimsPrincipal Member, Guid PageKey, Guid FormKey, string DefinitionVersion, string? SubmissionKey = null,
    IReadOnlyDictionary<string, string>? Parameters = null)
{
    /// <summary>
    /// The link field and verified master key for this detail. Custom resources can use it in their write predicate.
    /// </summary>
    public DataSources.DataSourceScope? ParentScope { get; init; }

    /// <summary>True when this record save includes pending row changes in one or more of its detail blocks.</summary>
    public bool HasDetailChanges { get; init; }

    /// <summary>Queue work that requires a validated submission and must finish before the resource saves.</summary>
    public Action<Func<CancellationToken, Task<FormResult?>>>? BeforeSave { get; init; }

    /// <summary>
    /// The form's other named controls as the browser submitted them: anything inside the form that is not bound to a
    /// field, such as a captcha token or a honeypot. Never null, and empty on anything but a submission. It comes from the
    /// browser like any other input, and AppBlocks neither stores nor validates it, so verify what matters in the resource.
    /// See <see cref="FormRequestValues.FormData"/> for its limits. On a form with an Anti-spam block, AppBlocks has already made
    /// that block's check, and the check's own control is left out of this.
    /// </summary>
    public IReadOnlyDictionary<string, string> FormData { get; init; } = FormRequestValues.NoFormData;
}

public sealed record FormResult(int Status, FormRecord? Record = null, IReadOnlyDictionary<string, string[]>? Errors = null)
{
    private int status = CheckStatus(Status);
    public int Status { get => status; init => status = CheckStatus(value); }
    private static int CheckStatus(int value) => value is >= 200 and < 300 or >= 400 and < 600 ? value
        : throw new ArgumentOutOfRangeException(nameof(Status), value, "A form result requires a success or error HTTP status.");
    public static FormResult Ok(FormRecord record) => new(200, record);
    public static FormResult Invalid(string field, string error) => new(422, Errors: new Dictionary<string, string[]> { [field] = [error] });
    public static FormResult Denied() => new(403);
    public static FormResult Missing() => new(404);
    public static FormResult Conflict() => new(409, Errors: new Dictionary<string, string[]> { [""] = [VisitorText.Text["recordChanged", "This record has changed. Reload it before saving."]] });
}

/// <summary>
/// A form class owns persistence, current-state authorization and business validation.
/// Every operation must enforce permission independently of the capabilities displayed by the UI, including whether an
/// anonymous visitor may perform it: on a page with no Public Access, they reach this class. Initialize and Load also run
/// when a page renders for an anonymous visitor, to learn whether to show a sign-in notice, so they must be safe to repeat.
/// </summary>
public interface IFormResource
{
    /// <summary>The stable key for a resource supplied by a provider that supports selection by key.</summary>
    Guid? ResourceKey => null;

    /// <summary>
    /// Whether to offer the action. Null defers Create and Open to the initial record and allows Lookup.
    /// Actual writes recheck permissions.
    /// </summary>
    ValueTask<bool?> OffersAsync(FormEntryAction action, ClaimsPrincipal visitor, CancellationToken ct) => new((bool?)null);

    /// <summary>
    /// Whether the resource merges updates with the current row itself. If true, updates contain only submitted fields,
    /// the parent link and changes made by processors. Otherwise the form fills omitted fields from the loaded record.
    /// </summary>
    bool AcceptsPartialUpdates => false;

    string Alias { get; }
    string ContractVersion { get; }
    IReadOnlyList<FormField> Fields { get; }
    Task<FormResult> InitializeAsync(FormExecutionContext context, CancellationToken ct);
    Task<FormResult> LoadAsync(string key, FormExecutionContext context, CancellationToken ct);
    Task<FormResult> CreateAsync(JsonElement input, FormExecutionContext context, CancellationToken ct);
    Task<FormResult> UpdateAsync(string key, JsonElement input, string? checksum, FormExecutionContext context, CancellationToken ct);
    Task<FormResult> DeleteAsync(string key, string? checksum, FormExecutionContext context, CancellationToken ct);

    /// <summary>
    /// Whether only a signed-in Umbraco Member reaches this class. When true, AppBlocks answers 401 to a caller with no
    /// account and 403 to a signed-in backoffice User with no Member session, before Initialize, Load, Create, Update or Delete
    /// runs, and an anonymous visitor sees the form's sign-in notice. The class still decides which Members may do what.
    /// </summary>
    bool RequireMember => false;

    /// <summary>
    /// Whether AppBlocks remembers a successful create by its submission key, so that a create sent again after a lost answer returns
    /// the record the first one made instead of calling <see cref="CreateAsync"/> a second time. Receipts are kept where a SQL data
    /// source's are, for <c>AppBlocks:DataSources:ReceiptLifetimeMinutes</c>. Leave it false in a class that makes its create safe to
    /// repeat itself, or that passes the submission to a SQL data source, which already does.
    /// </summary>
    bool RemembersCreates => false;
}

/// <summary>Typed command adapter with strict JSON binding and data-annotation validation.</summary>
public abstract class FormResource<TCreate, TUpdate> : IFormResource where TCreate : class where TUpdate : class
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) {
        // Keep serialization contracts with this resource's lifetime, including collectible command types.
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };
    public abstract string Alias { get; }
    public virtual string ContractVersion => "1";
    /// <inheritdoc cref="IFormResource.OffersAsync"/>
    public virtual ValueTask<bool?> OffersAsync(FormEntryAction action, ClaimsPrincipal visitor, CancellationToken ct) => new((bool?)null);
    /// <inheritdoc cref="IFormResource.AcceptsPartialUpdates"/>
    public virtual bool AcceptsPartialUpdates => false;
    /// <inheritdoc cref="IFormResource.RequireMember"/>
    public virtual bool RequireMember => false;
    /// <inheritdoc cref="IFormResource.RemembersCreates"/>
    public virtual bool RemembersCreates => false;
    public abstract IReadOnlyList<FormField> Fields { get; }
    public abstract Task<FormResult> InitializeAsync(FormExecutionContext context, CancellationToken ct);
    public abstract Task<FormResult> LoadAsync(string key, FormExecutionContext context, CancellationToken ct);
    public abstract Task<FormResult> DeleteAsync(string key, string? checksum, FormExecutionContext context, CancellationToken ct);
    protected abstract Task<FormResult> CreateAsync(TCreate input, FormExecutionContext context, CancellationToken ct);
    protected abstract Task<FormResult> UpdateAsync(string key, TUpdate input, string? checksum, FormExecutionContext context, CancellationToken ct);
    public Task<FormResult> CreateAsync(JsonElement input, FormExecutionContext context, CancellationToken ct)
        => Bind<TCreate>(input, value => CreateAsync(value, context, ct));
    public Task<FormResult> UpdateAsync(string key, JsonElement input, string? checksum, FormExecutionContext context, CancellationToken ct)
        => Bind<TUpdate>(input, value => UpdateAsync(key, value, checksum, context, ct));

    private static Task<FormResult> Bind<T>(JsonElement input, Func<T, Task<FormResult>> execute) where T : class
    {
        T? value;
        try {
            value = input.Deserialize<T>(Json);
        } catch (JsonException error) {
            return Task.FromResult(BindingError<T>(error.Path));
        }
        if (value is null) return Task.FromResult(FormResult.Invalid("", VisitorText.Text["formRecord", "Enter a form record."]));
        var properties = Json.GetTypeInfo(typeof(T)).Properties;
        var errors = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        void Add(ValidationResult? result, string fallback)
        {
            if (result is null) return;
            foreach (var name in result.MemberNames.DefaultIfEmpty(fallback))
            {
                var key = properties.FirstOrDefault(p => (p.AttributeProvider as MemberInfo)?.Name == name)?.Name ?? name;
                if (!errors.TryGetValue(key, out var messages)) errors[key] = messages = [];
                messages.Add(result.ErrorMessage ?? VisitorText.Text["fieldInvalidValue", "Invalid value."]);
            }
        }

        // Validator/TypeDescriptor keep process-wide metadata for validated types. Use the JSON contract so a
        // discarded runtime-compiled generation (and its annotated inputs) can be collected.
        foreach (var property in properties)
        {
            if (property.Get is null || property.AttributeProvider is not MemberInfo member) continue;
            var propertyValue = property.Get(value);
            var context = new ValidationContext(value) { MemberName = member.Name, DisplayName = member.GetCustomAttribute<DisplayAttribute>()?.GetName() ?? member.Name };
            var attributes = member.GetCustomAttributes<ValidationAttribute>(true).ToArray();
            if (attributes.OfType<RequiredAttribute>().FirstOrDefault()?.GetValidationResult(propertyValue, context) is { } required)
            {
                Add(required, property.Name);
                continue;
            }
            foreach (var attribute in attributes.Where(attribute => attribute is not RequiredAttribute))
                Add(attribute.GetValidationResult(propertyValue, context), property.Name);
        }
        var objectContext = new ValidationContext(value) { DisplayName = typeof(T).Name };
        if (errors.Count == 0)
            foreach (var attribute in typeof(T).GetCustomAttributes<ValidationAttribute>(true))
                Add(attribute.GetValidationResult(value, objectContext), "");
        if (errors.Count == 0 && value is IValidatableObject validatable)
            foreach (var result in validatable.Validate(objectContext)) Add(result, "");
        return errors.Count == 0 ? execute(value) : Task.FromResult(new FormResult(422,
            Errors: errors.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray())));
    }

    // System.Text.Json uses dot notation for simple names and brackets for array indexes and quoted names.
    private static readonly Regex PathSegment = new(@"\G(?:\.(?<property>[^.\[]+)|\['(?<property>.*?)'\]|\[\d+\])", RegexOptions.Singleline);

    private static FormResult BindingError<T>(string? path)
    {
        if (path is null or "$" || !path.StartsWith('$')) return FormResult.Invalid("", VisitorText.Text["formRecordType", "The value must match the form's input record."]);
        string? field = null;
        var type = typeof(T);
        foreach (Match part in PathSegment.Matches(path, 1))
        {
            var member = part.Groups["property"];
            if (member.Success) field ??= member.Value;
            if (!Json.TryGetTypeInfo(Nullable.GetUnderlyingType(type) ?? type, out var contract)) break;
            if (contract.ElementType is { } elementType)
            {
                type = elementType;
                continue;
            }
            if (contract.Kind != JsonTypeInfoKind.Object || !member.Success) break;
            var comparison = Json.PropertyNameCaseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var property = contract.Properties.FirstOrDefault(p => p.Name.Equals(member.Value, comparison));
            if (property is null)
            {
                if (contract.PolymorphismOptions is null && !contract.Properties.Any(p => p.IsExtensionData))
                    return FormResult.Invalid(field ?? "", VisitorText.Format("formUnknownProperty", "The form does not accept the property '{0}' at {1}.", member.Value, path));
                break;
            }
            if (property.CustomConverter is not null) break;
            type = property.PropertyType;
        }
        return FormResult.Invalid(field ?? "", VisitorText.Format("formInvalidProperty", "The value at {0} has an invalid type or format.", path));
    }
}

/// <summary>
/// Supplies resources defined outside code, such as published SQL data sources, which forms, record owners and tabular forms
/// bind as they bind registered C# resources. A C# resource keeps its alias when a provider offers the same one.
/// </summary>
public interface IFormResourceProvider
{
    IEnumerable<IFormResource> Resources { get; }
    Task<IEnumerable<IFormResource>> GetResourcesAsync() => Task.FromResult(Resources);
    IFormResource? FindByKey(Guid key) => Resources.FirstOrDefault(resource => resource.ResourceKey == key);
}
