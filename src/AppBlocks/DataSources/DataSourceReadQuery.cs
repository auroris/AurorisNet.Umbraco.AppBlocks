namespace AurorisNet.AppBlocks.DataSources;

/// <summary>A read-only SQL statement and its bound values for an external query engine. Values are never interpolated into SQL.</summary>
public sealed record DataSourceQueryCommand(string Sql, IReadOnlyDictionary<string, object?> Parameters);

/// <summary>
/// A prepared projection of a data source, without exposing the engine's execution plan. The caller must authorize the
/// read through <see cref="DataSourceQueries.AuthorizeAsync(DataSourceDefinition, Forms.FormExecutionContext, CancellationToken)"/>
/// before executing it. An additional predicate is trusted server SQL, such as an external engine's access placeholder.
/// </summary>
public sealed class DataSourceReadQuery
{
    private readonly DataSourcePlan plan;
    private readonly Func<DateTimeOffset> now;
    private readonly string? predicate;

    internal DataSourceReadQuery(DataSourcePlan plan, Func<DateTimeOffset> now, string? predicate)
    {
        this.plan = plan;
        this.now = now;
        this.predicate = predicate;
        FieldColumns = plan.Columns.Select(column => new DataSourceFieldColumn(column.Field, column.Column, column.Kind)).ToArray();
        Columns = FieldColumns.Select(column => column.Column).ToArray();
    }

    public IReadOnlyList<string> Columns { get; }
    /// <summary>The field aliases and database columns available to consumers such as schedule validation and authoring tools.</summary>
    public IReadOnlyList<DataSourceFieldColumn> FieldColumns { get; }
    public bool BindsUser => plan.BindsUser;

    /// <summary>The statement's shape with null parameter values, for schema discovery and authoring.</summary>
    public DataSourceQueryCommand Preview() => Build(_ => null);

    /// <summary>Binds one caller's values using one clock reading and the data source's date-time mode.</summary>
    public DataSourceQueryCommand Bind(DataSourceUser user, IReadOnlyDictionary<string, string>? parameters = null,
        IReadOnlyDictionary<string, object?>? applicationValues = null, string? linkField = null, string? parentKey = null)
    {
        var values = new BindVariableValues(user, parameters, now(), applicationValues);
        return Build(variable => values.Bind(variable, plan.Dialect), linkField, parentKey, user);
    }

    private DataSourceQueryCommand Build(Func<BindVariable, object?> value, string? linkField = null, string? parentKey = null, DataSourceUser? user = null)
    {
        var parameters = plan.Parameters();
        // Interactive Reports binds the :REPORT. names itself, as the dialect's own markers with the bare name.
        var from = plan.From(parameters, value, plan.Dialect.Marker, user);
        var restriction = plan.Restriction?.Render(parameters, value);
        // The restriction sits between brackets on lines of its own, as the dialect writes it, so a comment that ends it cannot take the closing bracket.
        var where = predicate is null ? restriction : predicate + (restriction is null ? "" : " AND (\n" + restriction + "\n)");
        var match = new List<(string Column, string Marker)>();
        if (linkField is not null) {
            var column = plan.Field(linkField) ?? plan.Columns.FirstOrDefault(c => c.Column.Equals(linkField, StringComparison.OrdinalIgnoreCase));
            if (column is null) throw new DataSourceException($"The report source has no detail link field '{linkField}'.");
            var typed = FieldValues.FromValue(parentKey, column.Kind, out var valid, plan.Definition.DateTimes);
            object? bound = null;
            if (valid)
            {
                try { bound = plan.Dialect.ToDatabase(typed, column.Kind, column.Target, plan.Definition.DateTimes); }
                catch (DataSourceException) { bound = null; }
            }
            match.Add((column.Column, parameters.Add(bound)));
        }
        var sql = plan.Dialect.Select(from, plan.ReadColumns, match, where);
        return new(sql, parameters.Bindings.ToDictionary(parameter => parameter.Name,
            parameter => SqlParameters.ProviderValue(parameter.Value)));
    }
}
