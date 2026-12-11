using System.Text.Json;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.DataSources;

namespace AurorisNet.AppBlocks.Forms;

/// <summary>Validates submitted form fields against their published lists of values.</summary>
public sealed class FormChoices(ListOfValuesService lists, ILogger<ListOfValuesService> logger)
{
    /// <summary>Changed values must be current choices; a server-loaded unchanged value can remain after its option is retired.</summary>
    public async Task<Dictionary<string, string[]>> ValidateAsync(FormDefinition form, JsonElement input, FormExecutionContext context, CancellationToken ct,
        IReadOnlyDictionary<string, object?>? stored = null)
    {
        var errors = new Dictionary<string, string[]>();
        if (input.ValueKind != JsonValueKind.Object) return errors;
        foreach (var block in form.Fields.Where(block => form.FieldBlockOf(block)?.OffersChoices == true))
        {
            var fieldBlock = form.FieldBlockOf(block)!;
            var settings = AppBlockSettings.Of(block.Content);
            if (fieldBlock.AllowsFreeText(settings)) continue;
            var selection = block.Content.Value<string>("listOfValues");
            var field = block.Content.Value<string>("field")!;
            if (string.IsNullOrWhiteSpace(selection) || !input.TryGetProperty(field, out var value) || value.ValueKind == JsonValueKind.Null || value.ToString().Length == 0) continue;
            if (stored?.TryGetValue(field, out var previous) == true && FieldValues.Unchanged(value, previous)) continue;
            try
            {
                var choices = await lists.ChoicesAsync(selection, context, ct);
                if (fieldBlock.StoresMultipleValues(settings))
                {
                    // Retired items already on this record may be reordered or removed, but cannot be added to another record.
                    ShuttleValue.TryParse(stored?.GetValueOrDefault(field)?.ToString(), out var previousItems);
                    if (value.ValueKind != JsonValueKind.String || !ShuttleValue.TryParse(value.GetString(), out var selected)
                        || selected.Any(item => !choices.Any(choice => choice.Value == item) && !previousItems.Contains(item, StringComparer.Ordinal)))
                        errors[field] = [VisitorText.Text["fieldChoices", "Select available choices."]];
                }
                else if (!choices.Any(choice => choice.Value == value.ToString())) errors[field] = [VisitorText.Text["fieldChoice", "Select an available choice."]];
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogWarning(error, "List {List} could not validate field {Field}.", selection, field);
                errors[field] = [VisitorText.Text["fieldChoicesUnavailable", "The choices for this field are not available. Reload the page and try again."]];
            }
        }
        return errors;
    }
}
