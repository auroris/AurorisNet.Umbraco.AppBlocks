using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;
using InteractiveReport.Core.Model;

namespace AurorisNet.AppBlocks.InteractiveReports.DataSources;

/// <summary>One parameter a report block declares, as its Report parameter element holds it.</summary>
/// <param name="Type">The Type radio list's choice: Text, Number, Date or Period.</param>
/// <param name="ListOfValues">The picked list of values, which fills a text parameter's choices; empty for none.</param>
public sealed record ReportParameterDeclaration(string Name, string Type, string Label, bool Required, string Default, string ListOfValues);

/// <summary>
/// A report block's parameters: read from its Parameters block list into Interactive Reports' declarations, checked when the block
/// is published, and given their choices for each request. Publishing, each request and the backoffice preview share this code.
/// Interactive Reports checks the rest of a declaration itself, when the report compiles.
/// </summary>
public static partial class ReportParameterDeclarations
{
    /// <summary>The element type of one parameter.</summary>
    public const string ElementAlias = "appReportParameter";

    /// <summary>The most choices a parameter offers, and the longest choice value, as Interactive Reports allows.</summary>
    public const int MaxChoices = 200;

    /// <summary>How the refusal of a <c>:REPORT.</c> name that no parameter binds begins.</summary>
    public const string UnboundPrefix = "The report's SQL uses :REPORT.";

    private static readonly string[] PeriodSuffixes = ["From", "To", "Start", "End", "StartSeconds", "EndSeconds", "EndMs"];

    [GeneratedRegex(@"\Ads[0-9]+\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex OwnParameterName();

    /// <summary>The parameters of a Parameters block list value, in the list's order; none for an empty or unset value.</summary>
    public static IReadOnlyList<ReportParameterDeclaration> Read(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return [];
        var list = BlockValueSets.Parse(value);
        var data = list.ContentData.ToDictionary(item => item.Key);
        return BlockValueSets.Layout(list).Select(item => data[item.ContentKey]).Select(item => {
            string Text(string alias) => BlockValueSets.Text(item, alias).Trim();
            return new ReportParameterDeclaration(Text("name"), Text("type"), Text("label"), Text("required") is "1" or "true" or "True",
                Text("defaultValue"), Text("listOfValues"));
        }).ToArray();
    }

    /// <summary>
    /// The block's own checks of its parameters, which Interactive Reports would refuse less helpfully or cannot check:
    /// names AppBlocks binds itself, and the lists of values that fill choices.
    /// </summary>
    /// <param name="findList">Finds a published list of values, as <see cref="PublishedDataCatalog.FindList"/> does.</param>
    public static void Check(IReadOnlyList<ReportParameterDeclaration> declared, Func<string, ListOfValuesDefinition?> findList, ICollection<string> errors)
    {
        foreach (var parameter in declared)
        {
            var label = parameter.Label.Length > 0 ? parameter.Label : parameter.Name;
            if (OwnParameterName().IsMatch(parameter.Name)) errors.Add($"Choose another name for {label}: names such as ds0 are AppBlocks' own parameters.");
            if (TypeOf(parameter) == ReportParameterType.Number && parameter.Default.Length > 0 && Number(parameter.Default) is null)
                errors.Add($"Enter a number for the default of {label}.");
            if (parameter.ListOfValues.Length == 0) continue;
            if (TypeOf(parameter) != ReportParameterType.Text) errors.Add("Only a text parameter can take its choices from a list of values.");
            if (parameter.Default.Length > 0) errors.Add("A parameter whose choices come from a list of values has no default.");
            if (findList(parameter.ListOfValues) is not { } list) errors.Add($"Select a published list of values for {label}.");
            else if (list.MaximumRows > MaxChoices)
                errors.Add($"Set Maximum rows to {MaxChoices} or fewer on the list of values for {label}; a parameter offers at most {MaxChoices} choices.");
        }
    }

    /// <summary>
    /// Interactive Reports' declarations, in order, without choices; null when there are none. A Number default is a JSON number, and
    /// every other default JSON text. A name used twice is refused here, since one name holds one declaration.
    /// </summary>
    public static Dictionary<string, ReportParameterSpec>? Specs(IReadOnlyList<ReportParameterDeclaration> declared, ICollection<string> errors)
    {
        if (declared.Count == 0) return null;
        var specs = new Dictionary<string, ReportParameterSpec>(StringComparer.Ordinal);
        foreach (var parameter in declared)
        {
            JsonElement? value = parameter.Default.Length == 0 ? null
                : TypeOf(parameter) == ReportParameterType.Number && Number(parameter.Default) is { } number ? JsonSerializer.SerializeToElement(number)
                : JsonSerializer.SerializeToElement(parameter.Default);
            if (!specs.TryAdd(parameter.Name, new ReportParameterSpec { Type = TypeOf(parameter), Label = parameter.Label, Required = parameter.Required, Default = value }))
                errors.Add($"Give each parameter its own name; {parameter.Name} is used more than once.");
        }
        return specs;
    }

    /// <summary>The names Interactive Reports binds for these declarations: each name, a period's six, and the cutoff's two.</summary>
    public static IReadOnlySet<string> BindNames(IReadOnlyDictionary<string, ReportParameterSpec>? parameters)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (parameters is not { Count: > 0 }) return names;
        foreach (var (name, spec) in parameters)
        {
            names.Add(name);
            if (spec.Type == ReportParameterType.Period) foreach (var suffix in PeriodSuffixes) names.Add(name + suffix);
        }
        names.Add("asOf"); names.Add("asOfSeconds");
        return names;
    }

    /// <summary>Refuses a data source whose row source names a <c>:REPORT.</c> value these declarations do not bind.</summary>
    public static void CheckReportNames(DataSourceDefinition source, IReadOnlyDictionary<string, ReportParameterSpec>? parameters, ICollection<string> errors)
    {
        var bound = BindNames(parameters);
        foreach (var name in source.ReportNames().Where(name => !bound.Contains(name)))
            errors.Add($"{UnboundPrefix}{name}, which none of its parameters binds. A period named p binds pFrom, pTo, pStart, pEnd, pStartSeconds, pEndSeconds and pEndMs, and every report with parameters binds asOf and asOfSeconds.");
    }

    /// <summary>
    /// A list of values' choices as a parameter offers them: each value trimmed, empty and repeated values left out, a blank label taking
    /// the value. Null when none remain, so the parameter is a text input. <paramref name="problem"/> names a value too long to offer.
    /// </summary>
    public static List<ReportParameterChoice>? Choices(IEnumerable<FormChoice> choices, out string? problem)
    {
        problem = null;
        var result = new List<ReportParameterChoice>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var choice in choices)
        {
            var value = choice.Value.Trim();
            if (value.Length == 0 || !seen.Add(value)) continue;
            if (value.Length > MaxChoices) { problem = $"the value {value[..20]}… is longer than {MaxChoices} characters"; return null; }
            result.Add(new ReportParameterChoice { Value = value, Label = string.IsNullOrWhiteSpace(choice.Label) ? value : choice.Label.Trim() });
        }
        return result.Count == 0 ? null : result;
    }

    /// <summary>
    /// Gives each text parameter with a list of values its choices, as the caller of <paramref name="context"/> may read them. A list
    /// with no rows leaves a text input, as Interactive Reports refuses an empty list, and so does one with more rows than its Maximum
    /// rows, which <paramref name="overLimit"/> is told of. Answers the problem when a list fails or holds a value too long to offer,
    /// and then no report is offered; null otherwise.
    /// </summary>
    public static async Task<string?> AddChoicesAsync(IReadOnlyList<ReportParameterDeclaration> declared, Dictionary<string, ReportParameterSpec> parameters,
        ListOfValuesService lists, FormExecutionContext context, Action<string> overLimit, CancellationToken ct)
    {
        foreach (var parameter in declared.Where(parameter => parameter.ListOfValues.Length > 0 && parameters.ContainsKey(parameter.Name)))
        {
            IReadOnlyList<FormChoice>? choices;
            try { choices = await lists.ChoicesWithinLimitAsync(parameter.ListOfValues, context, ct); }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                return $"the list of values {parameter.ListOfValues} for {parameter.Name} failed: {error.Message}";
            }
            if (choices is null)
            {
                overLimit($"its list of values {parameter.ListOfValues} for {parameter.Name} has more rows than its Maximum rows, so {parameter.Name} is a text input");
                continue;
            }
            parameters[parameter.Name].Choices = Choices(choices, out var problem);
            if (problem is not null) return $"the list of values {parameter.ListOfValues} for {parameter.Name} cannot be offered: {problem}";
        }
        return null;
    }

    private static ReportParameterType? TypeOf(ReportParameterDeclaration parameter) => parameter.Type.ToLowerInvariant() switch {
        "text" => ReportParameterType.Text, "number" => ReportParameterType.Number, "date" => ReportParameterType.Date, "period" => ReportParameterType.Period,
        _ => null,
    };

    private static decimal? Number(string text) => decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
        CultureInfo.InvariantCulture, out var number) ? number : null;
}
