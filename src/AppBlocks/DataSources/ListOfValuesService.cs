using AurorisNet.AppBlocks.Forms;

namespace AurorisNet.AppBlocks.DataSources;

public sealed class ListOfValuesService(PublishedDataCatalog catalog, DataSourceQueries queries)
{
    public async Task<IReadOnlyList<FormChoice>> ChoicesAsync(string selection, FormExecutionContext context, CancellationToken ct = default)
        => (await ChoicesAsync(selection, context, overLimit: false, ct))!;

    /// <summary>The list's choices, or null when the list has more rows than its Maximum rows, which <see cref="ChoicesAsync(string, FormExecutionContext, CancellationToken)"/> refuses.</summary>
    public Task<IReadOnlyList<FormChoice>?> ChoicesWithinLimitAsync(string selection, FormExecutionContext context, CancellationToken ct = default)
        => ChoicesAsync(selection, context, overLimit: true, ct);

    private async Task<IReadOnlyList<FormChoice>?> ChoicesAsync(string selection, FormExecutionContext context, bool overLimit, CancellationToken ct)
    {
        await catalog.LoadAsync();
        var list = catalog.FindList(selection) ?? throw new DataSourceException("The selected list of values is not published.");
        // One row more than the list allows tells a list over its limit from one at it.
        var result = overLimit
            ? await queries.QueryOrderedAsync(list.DataSource, context, list.MaximumRows == int.MaxValue ? int.MaxValue : list.MaximumRows + 1, null, firstRows: true, ct)
            : await queries.QueryAsync(list.DataSource, context, list.MaximumRows, ct);
        if (result.Rows.Count > list.MaximumRows) return null;
        // A choice is spelled as a field reading the same column spells its value, so a date compares as yyyy-MM-dd.
        var kind = result.Columns.FirstOrDefault(c => c.Name.Equals(list.ValueColumn, StringComparison.OrdinalIgnoreCase))?.Kind;
        string Value(object? value) => kind is null ? DataSourceQueries.ChoiceValue(value) : DataSourceQueries.ChoiceValue(value, kind, list.DataSource.DateTimes);
        return result.Rows.Where(row => row.GetValueOrDefault(list.ValueColumn) is not null)
            .Select(row => new FormChoice(Value(row.GetValueOrDefault(list.ValueColumn)), DataSourceQueries.ChoiceValue(row.GetValueOrDefault(list.DisplayColumn))))
            .DistinctBy(choice => choice.Value, StringComparer.Ordinal).ToArray();
    }
}
