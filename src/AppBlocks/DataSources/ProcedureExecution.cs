using System.Data.Common;
using System.Data;
using System.Globalization;
using AurorisNet.AppBlocks.Forms;

namespace AurorisNet.AppBlocks.DataSources;

internal static class ProcedureExecution
{
    internal static string Normalize(string name) => new(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    internal static object? SqlValue(ProcedureParameterInfo parameter, object? value)
    {
        var type = parameter.Kind.ToLowerInvariant().Split('(')[0].Trim() switch {
            "int" or "integer" or "int4" or "int32" => DbType.Int32,
            "bigint" or "int8" or "int64" => DbType.Int64,
            "smallint" or "int2" or "int16" => DbType.Int16,
            "tinyint" or "byte" => DbType.Byte,
            "number" or "numeric" or "decimal" or "money" => DbType.Decimal,
            "real" or "float" or "float4" or "float8" or "double precision" or "double" or "single" => DbType.Double,
            "bit" or "bool" or "boolean" => DbType.Boolean,
            "date" or "dateonly" => DbType.Date,
            "datetime" or "datetime2" or "timestamp" or "timestamp without time zone" => DbType.DateTime,
            "datetimeoffset" or "timestamp with time zone" or "timestamptz" => DbType.DateTimeOffset,
            "time" or "time without time zone" => DbType.Time,
            "uuid" or "uniqueidentifier" or "guid" => DbType.Guid,
            _ => DbType.String,
        };
        value = SqlParameters.ProviderValue(value);
        if (value is string text)
        {
            try
            {
                value = type switch {
                    DbType.Guid => Guid.Parse(text),
                    DbType.Date or DbType.DateTime => DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    DbType.DateTimeOffset => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture),
                    DbType.Time => TimeSpan.Parse(text, CultureInfo.InvariantCulture),
                    DbType.Boolean when text == "1" => true,
                    DbType.Boolean when text == "0" => false,
                    _ => Convert.ChangeType(text, type switch {
                        DbType.Int32 => typeof(int), DbType.Int64 => typeof(long), DbType.Int16 => typeof(short), DbType.Byte => typeof(byte),
                        DbType.Decimal => typeof(decimal), DbType.Double => typeof(double), DbType.Boolean => typeof(bool), _ => typeof(string),
                    }, CultureInfo.InvariantCulture),
                };
            }
            catch (Exception error) when (error is FormatException or OverflowException or InvalidCastException)
            { throw new ProcedureBindingException($"The value for {parameter.Name} is not valid for {parameter.Kind}."); }
        }
        return new TypedValue(value, type);
    }

    internal static ProcedureInvocation Bind(DataSourcePlan plan, ProcedureCallSpec call, string operation, DataSourceUser user,
        FormExecutionContext context, IReadOnlyDictionary<string, object?> values, Func<BindVariable, object?> value,
        DbConnection? connection, DbTransaction? transaction, bool deferred = false, string? key = null, DataSourceScope? scope = null)
    {
        var description = plan.Procedures?.Describe(call.Name);
        if (description is null || !description.Available) throw new ProcedureUnavailableException($"Procedure {call.Name} is unavailable.");
        if (!plan.ProcedureRevisions.TryGetValue(call.Name, out var revision) || revision != description.Revision)
            throw new ProcedureUnavailableException($"Procedure {call.Name} changed. Reload the form.");
        var args = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        object? Bound(ProcedureParameterInfo parameter, object? input) => description.Connection is null
            ? SqlParameters.ProviderValue(input) : SqlParameters.ProviderValue(SqlValue(parameter, input));
        foreach (var parameter in description.Parameters.Where(p => p.Input && !p.Context && !p.RawBody))
        {
            var explicitArg = call.Arguments.FirstOrDefault(a => a.Name.Equals(parameter.Name, StringComparison.OrdinalIgnoreCase));
            if (explicitArg is not null)
            {
                var protectedColumn = plan.Columns.FirstOrDefault(c => (plan.Keys.Contains(c) && operation is "Update" or "Delete"
                    || plan.IsAudit(c) || (scope ?? context.ParentScope)?.Field.Equals(c.Field, StringComparison.OrdinalIgnoreCase) == true)
                    && (Normalize(c.Field) == Normalize(parameter.Name) || Normalize(c.Column) == Normalize(parameter.Name)));
                if (protectedColumn is not null) throw new ProcedureBindingException($"The verified field {protectedColumn.Field} cannot be overridden.");
                var explicitValue = explicitArg.Variable is { } variable
                    ? variable.Kind == BindVariableKind.Field
                        ? values.FirstOrDefault(p => Normalize(p.Key) == Normalize(variable.Name!)).Value
                        : value(variable)
                    : explicitArg.Literal;
                args[parameter.Name] = Bound(parameter, explicitValue);
                continue;
            }
            var matches = values.Where(p => Normalize(p.Key) == Normalize(parameter.Name)
                || plan.Field(p.Key) is { } column && Normalize(column.Column) == Normalize(parameter.Name)).ToArray();
            if (matches.Length > 1) throw new ProcedureBindingException($"More than one field matches {parameter.Name}.");
            if (matches.Length == 1) { args[parameter.Name] = Bound(parameter, matches[0].Value); continue; }
            if (parameter.Required && !parameter.HasDefault)
                throw new ProcedureBindingException($"Procedure {call.Name} requires an input for {parameter.Name}.");
        }
        return new(call.Name, operation, plan.Definition.Connection, values, args, user, context.Member, connection, transaction,
            deferred, plan.Definition.Alias, revision, context, key, scope ?? context.ParentScope);
    }

    internal static async Task<ProcedureResult> InvokeAsync(IProcedureInvoker? invoker, ProcedureInvocation invocation, CancellationToken ct)
    {
        if (invoker is null) throw new ProcedureUnavailableException("The Code plugin is unavailable.");
        return await invoker.InvokeAsync(invocation, ct);
    }

    internal static async Task AuthorizeAsync(IProcedureInvoker? invoker, ProcedureInvocation invocation, CancellationToken ct)
    {
        if (invoker is null) throw new ProcedureUnavailableException("The Code plugin is unavailable.");
        await invoker.AuthorizeAsync(invocation, ct);
    }
}
