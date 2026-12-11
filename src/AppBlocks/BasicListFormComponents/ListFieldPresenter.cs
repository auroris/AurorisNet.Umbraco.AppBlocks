using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Forms;

namespace AurorisNet.AppBlocks.BasicListFormComponents;

internal sealed class ListFieldPresentation(string labelFor, ListControl control, AppBlockSettings settings) : AppFieldPresentation(labelFor)
{
    public ListControl Control { get; } = control;
    public AppBlockSettings Settings { get; } = settings;
}

internal sealed record ListFieldViewModel(AppFieldControl Control, ListControl ControlType, IReadOnlyList<FormChoice> Choices,
    string? Problem, string? Placeholder, bool FreeText, int MaxOptions);

internal sealed class ListFieldPresenter(Func<string, FormExecutionContext, CancellationToken, Task<IReadOnlyList<FormChoice>>> loadChoices,
    AppBlocksText text, ILogger<ListFieldPresenter>? logger = null)
{
    public async Task<ListFieldViewModel> PrepareAsync(AppFieldControl field, HttpContext http)
    {
        var presentation = (ListFieldPresentation)field.Presentation;
        var selection = presentation.Settings.Text("listOfValues");
        var choices = field.Field.Choices ?? [];
        string? problem = null;
        if (!string.IsNullOrWhiteSpace(selection))
        {
            try
            {
                var context = new FormExecutionContext(http.User, field.View.Page.Key, field.Form.Block.ContentKey, field.Form.Revision,
                    Parameters: FormRequestValues.Parameters(http.Request.Query));
                choices = await loadChoices(selection, context, http.RequestAborted);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger?.LogWarning(error, "The choices of list of values {List} for field {Field} on page {Page} could not be loaded.",
                    selection, field.Field.Key, field.View.Page.Key);
                choices = [];
                problem = text["choicesUnavailable", "The choices for this field are not available. Try reloading the page."];
            }
        }

        var control = presentation.Control;
        if (control is ListControl.SearchSelect or ListControl.Shuttle)
        {
            var csv = control == ListControl.Shuttle || field.Multiple;
            choices = choices.Where(choice => csv ? ShuttleValue.IsItemValue(choice.Value) : !string.IsNullOrWhiteSpace(choice.Value))
                .DistinctBy(choice => choice.Value, StringComparer.Ordinal).ToArray();
        }

        var freeText = control == ListControl.SearchSelect && field.FieldBlock.AllowsFreeText(presentation.Settings);
        var placeholder = field.Placeholder ?? (control switch {
            ListControl.SearchSelect when freeText => text["searchOrEnter", "Search or enter a value"],
            ListControl.SearchSelect => text["searchChoices", "Search choices"],
            ListControl.Select => text["selectValue", "Select a value"],
            _ => null,
        });
        var maxOptions = control == ListControl.SearchSelect ? ListFieldBlock.MaxOptions(field.Content) ?? 0 : 0;
        return new(field, control, choices, problem, placeholder, freeText, maxOptions);
    }
}
