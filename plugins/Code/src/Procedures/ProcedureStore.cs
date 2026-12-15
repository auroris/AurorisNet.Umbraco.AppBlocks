using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AurorisNet.AppBlocks.Api;
using AurorisNet.AppBlocks.Code;
using Microsoft.Extensions.Options;

namespace AurorisNet.AppBlocks.Procedures;

internal sealed record ProcedureFile(IReadOnlyList<ProcedureDefinition> Entries, string Revision, IReadOnlyList<string> Problems)
{
    internal ProcedureDefinition? Find(string name) => Entries.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Only the registry owns procedure paths. Hold the edit gate across read, deploy and replacement.</summary>
internal sealed class ProcedureStore(IConfiguration configuration, IHostEnvironment environment)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter<ProcedureMethod>(JsonNamingPolicy.SnakeCaseUpper, false),
            new JsonStringEnumConverter(null, false) },
    };
    internal static string Hash(string source) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
    private readonly SettingsFile<ProcedureFile> file = new(() => Path.Combine(configuration["AppBlocks:DataRoot"] ?? environment.ContentRootPath,
        "App_Data", "AppBlocks", "procedures.json"), Parse);
    private volatile ProcedureFile last = new([], Hash(""), []);
    internal SemaphoreSlim Gate { get; } = new(1, 1);

    private static ProcedureFile Parse(string? text)
    {
        if (text == null) return new([], Hash(""), []);
        using var doc = JsonDocument.Parse(text);
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("procedures", out var list) || list.ValueKind != JsonValueKind.Array)
            throw new JsonException("Expected a procedures array.");
        var entries = new List<ProcedureDefinition>();
        var problems = new List<string>();
        var i = 0;
        foreach (var item in list.EnumerateArray())
        {
            i++;
            try
            {
                var entry = item.Deserialize<ProcedureDefinition>(Json);
                if (entry is not { Name.Length: > 0, Parameters: not null, MemberGroups: not null, Columns: not null }
                    || entry.Parameters.Any(p => p?.Name is null || p.Kind is null) || entry.Columns.Any(c => c?.Name is null || c.Kind is null)
                    || entry.MemberGroups.Any(string.IsNullOrWhiteSpace)) throw new JsonException("Invalid name or metadata.");
                entries.Add(entry);
            }
            catch (JsonException error) { problems.Add($"procedures.json entry {i}: {error.Message}"); }
        }
        var duplicates = entries.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToArray();
        foreach (var name in duplicates)
        {
            problems.Add($"Duplicate procedure: {name}.");
            entries.RemoveAll(p => string.Equals(name, p.Name, StringComparison.OrdinalIgnoreCase));
        }
        return new(entries, Hash(text), problems);
    }

    internal ProcedureFile Read()
    {
        try { return last = file.Read(); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return last with { Problems = [$"Cannot read procedures.json: {ex.Message}"] };
        }
    }

    internal bool OwnsPath(string path)
    {
        var relative = path.Trim().Replace('\\', '/').TrimEnd('/');
        return Read().Entries.Any(p => p.CodePath is { } code && (code.Equals(relative, StringComparison.OrdinalIgnoreCase)
            || code.StartsWith(relative + "/", StringComparison.OrdinalIgnoreCase)));
    }

    internal ProcedureFile Check(string? revision)
    {
        file.Invalidate();
        var current = Read();
        if (current.Problems.Count > 0) throw new ProcedureConflictException(string.Join(" ", current.Problems));
        if (current.Revision != revision) throw new ProcedureConflictException("The procedure registry changed. Reload before saving.");
        return current;
    }

    internal async Task<ProcedureFile> SaveAsync(ProcedureFile expected, IEnumerable<ProcedureDefinition> entries, CancellationToken ct)
    {
        var text = JsonSerializer.Serialize(new { procedures = entries.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase) }, Json);
        Check(expected.Revision);
        await file.WriteAsync(text, ct);
        return Read();
    }
}

internal sealed partial class ProcedureValidator(IOptions<ApiEndpointOptions> options)
{
    [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]{0,62}\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex Identifier();
    private const string Keywords = " abstract as base bool break byte case catch char checked class const continue decimal default delegate do double else enum event explicit extern false finally fixed float for foreach goto if implicit in int interface internal is lock long namespace new null object operator out override params private protected public readonly ref return sbyte sealed short sizeof stackalloc static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using virtual void volatile while ";

    internal ApiRouteTemplate? Template(ProcedureDefinition entry, ICollection<string> errors)
        => entry.Route == null ? null : ApiRouteTemplate.Parse(entry.Route, errors, options.Value.MaxRouteSegments);

    internal static bool Groups(string name) => name.Replace("_", "").Equals("abmembergroups", StringComparison.OrdinalIgnoreCase);
    internal static bool Body(string name) => name.Replace("_", "").Equals("abbody", StringComparison.OrdinalIgnoreCase);
    internal ProcedureDefinition Validate(ProcedureDefinition entry, bool signature = true)
    {
        var errors = new List<string>();
        if (string.IsNullOrEmpty(entry.Name) || !Identifier().IsMatch(entry.Name) || Keywords.Contains(" " + entry.Name + " ", StringComparison.Ordinal))
            errors.Add("Use a name of up to 63 letters, digits and underscores starting with a letter, excluding C# keywords.");
        if (entry.Location == ProcedureLocation.CSharp)
            entry = entry with { CodePath = CodeFolder.Normalize(entry.CodePath, true) };
        else if (entry.CodePath != null) errors.Add("A database procedure cannot own a C# file.");
        if (entry.Method.HasValue != (entry.Route != null) || (entry.Route != null && entry.Callers is null))
            errors.Add("A route needs a method and an explicit caller rule.");
        if (entry.Callers == ProcedureCallers.Anonymous && entry.Method == ProcedureMethod.Post && !entry.AllowAnonymousPost)
            errors.Add("Confirm that anonymous visitors may POST to this route.");
        if (entry.Callers == ProcedureCallers.MemberGroups && entry.MemberGroups.Count == 0) errors.Add("Choose at least one Member group.");
        if (entry.MaximumRows is < 1 or int.MaxValue) errors.Add("Enter a positive maximum row count below 2147483647.");
        var route = Template(entry, errors);
        if (signature)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var parameters = new List<ProcedureParameter>();
            foreach (var p in entry.Parameters)
            {
                if (!names.Add(p.Name)) errors.Add($"Duplicate parameter {p.Name}.");
                if (entry.Location == ProcedureLocation.Database && (Groups(p.Name) || Body(p.Name))
                    && (p.Direction != ProcedureDirection.In || !TextInput(p.StoreType ?? p.Kind)))
                    errors.Add($"{p.Name} must be a text input.");
                var source = p.Direction == ProcedureDirection.Out ? ParameterSource.Output
                    : Groups(p.Name) || p.Source == ParameterSource.Context ? ParameterSource.Context
                    : route is null ? ParameterSource.DataSource
                    : route.Parameters.Contains(p.Name, StringComparer.OrdinalIgnoreCase) ? ParameterSource.Path
                    : entry.Method == ProcedureMethod.Post ? ParameterSource.Body : ParameterSource.Query;
                if (Body(p.Name) && source != ParameterSource.Body && entry.RenameFromRevision == null)
                    errors.Add("ab_body is available only for a JSON POST.");
                parameters.Add(p with { Source = source });
            }
            foreach (var key in route?.Parameters ?? [])
                if (!parameters.Any(p => p.Source == ParameterSource.Path && p.Name.Equals(key, StringComparison.OrdinalIgnoreCase)))
                    errors.Add($"AB0204: Route parameter {key} must match an input.");
            entry = entry with { Parameters = parameters };
        }
        if (errors.Count != 0) throw new InvalidOperationException(string.Join(" ", errors));
        return entry with { Route = route?.Text };
    }

    private static bool TextInput(string kind) => kind.Split('(')[0].Trim().ToLowerInvariant() is
        "varchar" or "nvarchar" or "varchar2" or "nvarchar2" or "text" or "ntext" or "character varying"
        or "char" or "nchar" or "clob" or "nclob" or "string" or "json" or "jsonb";
}
