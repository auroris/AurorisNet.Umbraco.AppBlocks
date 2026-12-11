using System.Text.Json;
using InteractiveReport.AspNetCore;
using InteractiveReport.Core.Model;
using Umbraco.Cms.Core.Services;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.InteractiveReports.DataSources;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.DocumentOutput;
using AurorisNet.AppBlocks.InteractiveReports.Blocks;

namespace AurorisNet.AppBlocks.InteractiveReports;

public sealed class InteractiveReportBlock(ReportDefinitionCompiler compiler,
    PublishedReportCatalog definitions, IContentService contents, AurorisNet.AppBlocks.Connections.ConnectionCatalog managed,
    PublishedDataCatalog? lists = null) : IAppBlockPlugin
{
    public string Alias => ReportBlocks.Alias;
    public string ViewPath => "~/Views/Partials/ApplicationBlocks/InteractiveReport.cshtml";
    /// <summary>The page resolves who is calling for this block, as for a form. An anonymous visitor may then use it where the page and its source allow.</summary>
    public bool RequiresUser => true;

    /// <summary>The lists of values a parameter picks, which publishing checks.</summary>
    public Task LoadAsync() => lists?.LoadAsync() ?? Task.CompletedTask;

    /// <summary>
    /// The block's checks. A report that follows another, by Parameters from, is checked against that one block of the same block
    /// value, from the follower's side, so every refusal is located on the follower.
    /// </summary>
    public void Validate(AppBlockValidation validation)
    {
        var block = validation.Element;
        var errors = validation.Errors;
        var key = block.GetProperty("key").GetGuid();
        var own = ReportParameterDeclarations.Read(Text(block, "parameters"));
        Dictionary<string, ReportParameterSpec>? parameters = null;
        var follows = Text(block, "parameterSource").Trim();
        if (follows.Length > 0)
        {
            if (own.Count > 0) errors.Add("A report that takes its parameters from another declares none of its own.");
            var followed = Guid.TryParse(follows, out var sourceKey) ? validation.Other(sourceKey) : null;
            if (sourceKey == key) errors.Add("Choose another report for Parameters from: a report cannot follow itself.");
            else if (followed is null || followed.Alias != Alias) errors.Add("Choose a report on this page for Parameters from.");
            else
            {
                var heading = followed.Text("heading").Trim() is { Length: > 0 } text ? text : "The chosen report";
                var shared = ReportParameterDeclarations.Read(followed.Text("parameters"));
                if (followed.Text("parameterSource").Trim().Length > 0) errors.Add($"{heading} follows another report. Choose the report that shows the parameter bar.");
                else if (shared.Count == 0) errors.Add($"{heading} has no parameters to share.");
                // The source's own declarations; their problems are the source's to report.
                else parameters = ReportParameterDeclarations.Specs(shared, new List<string>());
            }
        }
        else
        {
            ReportParameterDeclarations.Check(own, selection => lists?.FindList(selection), errors);
            parameters = ReportParameterDeclarations.Specs(own, errors);
        }
        if (Text(block, "downloadOnly") is "1" or "true" or "True")
        {
            if (Text(block, "heading").Trim().Length == 0) errors.Add("A download-only report needs a Heading: it labels the button.");
            if (Text(block, "controls").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } controls
                && !controls.Any(control => ReportFeatures.Canonical(control) == ReportFeatures.Download))
                errors.Add("A download-only report needs the download control.");
        }
        var reading = new List<string>();
        var authored = definitions.ReadBlockReport(key, property => Text(block, property), reading, parameters);
        // A follower without a usable source has nothing to check its SQL's names against: the refusal above says what to fix.
        errors.AddRange(follows.Length > 0 && parameters is null ? reading.Where(error => !error.StartsWith(ReportParameterDeclarations.UnboundPrefix, StringComparison.Ordinal)) : reading);
        if (authored is null) return;
        var source = authored.Definition;
        var sourceName = authored.Alias;
        var definition = JsonSerializer.Deserialize<ReportDefinition>(JsonSerializer.Serialize(source, IrJson.Options), IrJson.Options)!;
        if (Text(block, "pageSize") is { Length: > 0 } pageSize && pageSize != "0") {
            if (!int.TryParse(pageSize, out var size) || size < 1 || size > source.MaxPageSize) errors.Add($"Report page size must be between 1 and {source.MaxPageSize}.");
            else definition.DefaultPageSize = size;
        }
        // Control names are Interactive Reports' feature tokens, as for a report definition node.
        if (Text(block, "controls").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Any(c => ReportFeatures.Canonical(c) is null)) errors.Add("The report contains an unknown control name.");
        var hasOpenTarget = Text(block, "formOnThisPage") is "1" or "True" or "true" || Text(block, "formPage").Length > 0;
        var hasCreateTarget = hasOpenTarget || Text(block, "createFormPage").Length > 0;
        if (Text(block, "openForm").Trim() is { Length: > 0 } openForm) {
            if (!Guid.TryParse(openForm, out _)) errors.Add("Choose a valid Open form, or leave it empty.");
            else if (!hasOpenTarget) errors.Add("Select a Form page or turn on Form on this page before choosing an Open form.");
        }
        if (Text(block, "createForm").Trim() is { Length: > 0 } createForm) {
            if (!Guid.TryParse(createForm, out _)) errors.Add("Choose a valid Create form, or leave it empty.");
            else if (!hasCreateTarget) errors.Add("Select a Form page, Create form page, or turn on Form on this page before choosing a Create form.");
        }
        var keyColumn = Text(block, "keyColumn");
        var checkColumn = false;
        if (hasCreateTarget) {
            var open = ReportLinkRule.Read(ReportLinkRule.Open, alias => Text(block, alias));
            var create = ReportLinkRule.Read(ReportLinkRule.Create, alias => Text(block, alias));
            checkColumn = hasOpenTarget && open.Visibility != ReportLinkVisibility.Hidden;
            if (checkColumn && keyColumn.Length == 0) errors.Add("Select the record key column for the form link.");
            if (create.Visibility == ReportLinkVisibility.Groups && !create.HasGroups) errors.Add("Select at least one group for the Create button.");
            if (hasOpenTarget && open.Visibility == ReportLinkVisibility.Groups && !open.HasGroups) errors.Add("Select at least one group for the Open link.");
        }
        if (Text(block, "paperReport") is { Length: > 0 } paper) {
            PaperReport(paper, errors);
            checkColumn = true;
        }
        if (checkColumn && keyColumn.Length > 0 && definitions.SourceColumns(authored.DataSource!) is { } columns
            && !columns.Contains(keyColumn, StringComparer.OrdinalIgnoreCase)) errors.Add($"The record key column {keyColumn} is not a column of the report {sourceName}.");
        if (Text(block, "initialState") is { Length: > 0 } state) {
            definition.DefaultState = JsonSerializer.Deserialize<ReportState>(state, IrJson.Options) ?? throw new JsonException("Starting view must be a report document.");
            if (definition.DefaultState.Tables?.Values.Any(t => t.Schema is { Count: > 0 }) == true) errors.Add("Capture the starting view without its transient schema cache.");
            // A starting view with a cutoff would freeze the report at that moment, and its values belong on the parameters.
            if (definition.DefaultState.Parameters is not null || definition.DefaultState.AsOf is not null)
            {
                errors.Add("Capture the starting view without parameter values. Set defaults on the parameters.");
                return;
            }
        }
        AurorisNet.AppBlocks.InteractiveReports.Connections.ManagedReportCompiler.CompileManaged(compiler, sourceName, definition, managed);
    }


    /// <summary>Print opens /api/paper-reports/{key}, which only a Paper report node answers. A node not yet imported is not judged.</summary>
    private void PaperReport(string picked, List<string> errors) => AurorisNet.AppBlocks.Blocks.AppBlocksValidator.PaperReport(contents, picked, errors);


    private static string Text(JsonElement block, string alias) {
        var properties = block.GetProperty("values").EnumerateArray().Where(p => p.GetProperty("alias").GetString() == alias).ToArray();
        if (properties.Length == 0) return "";
        var value = properties[0].GetProperty("value");
        return value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? "" : value.ToString();
    }

}
