using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;
using Microsoft.Extensions.Options;

namespace AurorisNet.AppBlocks.Tabular;

internal sealed class TabularBlockPlugin(IOptions<TabularOptions>? options = null, PublishedDataCatalog? definitions = null) : IAppBlockPlugin
{
    public string Alias => BlockDefinitionKeys.TabularAlias;
    public string ViewPath => "~/Views/Partials/ApplicationBlocks/Tabular.cshtml";
    public bool RequiresUser => false;
    public bool VariesByData => true;
    public bool RequiresGridAllowance => false;

    /// <summary>
    /// A tabular form edits the rows of a published data source that belong to one record, so the data source must be
    /// one the engine writes, the link field one it can set on every new row, and every column a field of it. A new
    /// row must be completable from the columns, the link and the defaults, unless the block never adds rows. Without
    /// a catalogue, as in a test without content, a data source the registry does not know is not judged.
    /// </summary>
    public void Validate(AppBlockValidation block)
    {
        var errors = block.Errors;
        block.CheckOwner("Tabular form", "A", "rows", "rows", TabularBlock.OwnerResourceAlias, TabularBlock.OwnerKeyAlias);
        var maxRows = options?.Value.MaxRows ?? TabularBlock.MaxRowsLimit;
        if (block.Text(TabularBlock.MaxRowsAlias) is { Length: > 0 } rows
            && (!int.TryParse(rows, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var limit) || limit < 1 || limit > maxRows))
            errors.Add($"The tabular form's row limit must be a whole number from 1 to {maxRows}.");
        var settings = TabularBlock.Read(block.Text, maxRows);
        if (settings.DataSource.Length == 0) { errors.Add("Select a published data source for the tabular form."); return; }
        var resource = block.Resource(settings.DataSource);
        if (resource is null && definitions is null) return;
        if (resource is null) { errors.Add($"'{settings.DataSource}' is not a published data source, so the tabular form cannot edit its rows."); return; }
        if (resource is not SqlDataSource source) { errors.Add("Select a published data source for the tabular form. Rows provided by a form class cannot be edited as a table."); return; }
        // Its fields come from its database; without them every name would look wrong.
        if (source.Problem is { } problem) { errors.Add($"The data source {source.Alias} is not available: {problem}"); return; }
        var fields = source.Fields;
        FormField? Field(string name) => fields.FirstOrDefault(f => f.Key.Equals(name, StringComparison.OrdinalIgnoreCase));
        var link = settings.LinkField.Length == 0 ? null : Field(settings.LinkField);
        if (settings.LinkField.Length == 0) errors.Add($"Name the tabular form's link field: the field of {source.Alias} that holds the record's key.");
        else if (link is null) errors.Add($"'{settings.LinkField}' is not a field of {source.Alias}, so it cannot link rows to their record.");
        else if (link.ReadOnly) errors.Add("The link field must be a field the data source writes; keys the database assigns and read-only fields cannot link rows to their record.");
        foreach (var name in settings.Fields)
        {
            if (Field(name) is null) errors.Add($"'{name}' is not a field of {source.Alias}, so the tabular form cannot show it.");
            else if (name.Equals(settings.LinkField, StringComparison.OrdinalIgnoreCase)) errors.Add("The link field cannot be a column of the tabular form; the server sets it on every row.");
        }
        if (settings.ReadOnly || settings.HideAdd) return;
        var shown = settings.Columns(fields).Select(f => f.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var field in fields.Where(f => f.Required && !f.ReadOnly && !f.HasServerDefault && !shown.Contains(f.Key) && f != link))
            errors.Add($"Required field '{field.Key}' of {source.Alias} must be a column of the tabular form, or have a default.");
    }
}
