using System.Collections;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AurorisNet.AppBlocks.Code;
using AurorisNet.AppBlocks.DataSources;

namespace AurorisNet.AppBlocks.Procedures;

/// <summary>Discovers and invokes procedures within a single serving generation.</summary>
internal sealed class CSharpProcedureExecutor(IServiceProvider services)
{
    private static string Normal(string name) => name.Replace("_", "", StringComparison.Ordinal).ToUpperInvariant();
    private static bool Groups(string name) => Normal(name) == "ABMEMBERGROUPS";
    private static bool ContextType(Type t) => t == typeof(ProcedureContext) || t == typeof(CancellationToken)
        || t == typeof(HttpContext) || t == typeof(ClaimsPrincipal) || t == typeof(DataSourceUser);
    private static bool Simple(Type t)
    {
        t = Nullable.GetUnderlyingType(t) ?? t;
        return t.IsEnum || t == typeof(string) || t == typeof(bool) || t == typeof(byte) || t == typeof(sbyte)
            || t == typeof(short) || t == typeof(ushort) || t == typeof(int) || t == typeof(uint)
            || t == typeof(long) || t == typeof(ulong) || t == typeof(decimal) || t == typeof(double)
            || t == typeof(float) || t == typeof(Guid) || t == typeof(DateOnly) || t == typeof(TimeOnly)
            || t == typeof(DateTime) || t == typeof(DateTimeOffset);
    }
    private static Type? Element(Type t)
    {
        if (t.IsArray) return t.GetElementType();
        if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IReadOnlyList<>)) return t.GetGenericArguments()[0];
        return null;
    }
    private static bool Bindable(Type t) => Simple(t) || Element(t) is { } element && Simple(element)
        || Element(t) is null && t.IsClass && t != typeof(object) && t != typeof(Type) && !typeof(Delegate).IsAssignableFrom(t);

    private static (Type Type, MethodInfo Method) Find(ProcedureDefinition entry, CodeGeneration generation)
    {
        var types = generation.TypeFiles.Keys.Where(t => t.IsClass && !t.IsAbstract && t.IsVisible
            && !t.ContainsGenericParameters && t.Name == entry.Name).ToArray();
        if (types.Length == 0) throw new InvalidOperationException("AB0201: No public concrete class has the procedure name.");
        if (types.Length > 1) throw new InvalidOperationException("AB0202: More than one public class has the procedure name.");
        var type = types[0];
        if (entry.CodePath is null || !string.Equals(generation.TypeFiles[type], CodeFolder.Normalize(entry.CodePath, true), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("AB0201: The procedure class is missing from its registered file.");
        var methods = type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.Name is "Execute" or "ExecuteAsync").ToArray();
        if (methods.Length != 1 || methods[0].ContainsGenericParameters)
            throw new InvalidOperationException("AB0203: Provide exactly one public instance Execute or ExecuteAsync method.");
        var method = methods[0];
        if (method.GetParameters().Any(p => Groups(p.Name ?? "") && p.ParameterType != typeof(string)
            || !ContextType(p.ParameterType) && !Bindable(p.ParameterType)))
            throw new InvalidOperationException("AB0205: A parameter type cannot be bound.");
        var path = (entry.Route ?? "").Split('/').Where(s => s.StartsWith(':')).Select(s => s[1..]);
        if (path.Any(name => !method.GetParameters().Any(p => !ContextType(p.ParameterType) && !Groups(p.Name ?? "") && Normal(p.Name ?? "") == Normal(name))))
            throw new InvalidOperationException("AB0204: A route parameter has no matching method input.");
        return (type, method);
    }

    internal static ProcedureDefinition Describe(ProcedureDefinition entry, CodeGeneration generation)
        => Describe(entry, generation, out _);

    internal static ProcedureDefinition Describe(ProcedureDefinition entry, CodeGeneration generation, out bool httpOnly)
    {
        var (_, method) = Find(entry, generation);
        var path = (entry.Route ?? "").Split('/').Where(s => s.StartsWith(':')).Select(s => Normal(s[1..])).ToHashSet();
        var nullable = new NullabilityInfoContext();
        var parameters = method.GetParameters().Select(p =>
        {
            var name = p.Name ?? "";
            var source = ContextType(p.ParameterType) || Groups(name) ? ParameterSource.Context
                : path.Contains(Normal(name)) ? ParameterSource.Path
                : entry.Method == ProcedureMethod.Post ? ParameterSource.Body
                : entry.Route is null ? ParameterSource.DataSource : ParameterSource.Query;
            var optional = p.HasDefaultValue || Nullable.GetUnderlyingType(p.ParameterType) is not null
                || !p.ParameterType.IsValueType && nullable.Create(p).ReadState == NullabilityState.Nullable;
            return new ProcedureParameter(name, source, (Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType).Name, ProcedureDirection.In,
                source != ParameterSource.Context && !optional, p.HasDefaultValue);
        }).ToArray();
        var resultType = method.ReturnType;
        while (resultType.IsGenericType && resultType.GetGenericTypeDefinition() is var generic
            && (generic == typeof(Task<>) || generic == typeof(ValueTask<>))) resultType = resultType.GetGenericArguments()[0];
        httpOnly = typeof(IResult).IsAssignableFrom(resultType);
        var sequence = resultType.GetInterfaces().Append(resultType).FirstOrDefault(t => t.IsGenericType
            && (t.GetGenericTypeDefinition() == typeof(IEnumerable<>) || t.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>)));
        if (sequence is not null && resultType != typeof(string)) resultType = sequence.GetGenericArguments()[0];
        var columns = !httpOnly && resultType.IsClass && resultType != typeof(string) && resultType != typeof(void)
            ? resultType.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetMethod is not null)
                .Select(p => new ProcedureColumn(p.Name, (Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType).Name)).ToArray() : [];
        var text = generation.SourceFiles[CodeFolder.Normalize(entry.CodePath, true)] ?? "";
        return entry with { Parameters = parameters, Columns = columns,
            SourceSha256 = ProcedureStore.Hash(text) };
    }

    internal static string Rename(string source, string oldName, string newName)
        => RoslynProbe.Rename(source, oldName, newName);

    /// <summary>Bound values live only for the duration of a call. Policy values contain no collectible types.</summary>
    internal sealed record BoundCall(Type Type, MethodInfo Method, object?[] Values, IReadOnlyDictionary<string, object?> PolicyArguments);

    internal static BoundCall BindArguments(ProcedureDefinition entry, CodeGeneration generation,
        IReadOnlyDictionary<string, object?> arguments, JsonElement? body)
    {
        var (type, method) = Find(entry, generation);
        var parameters = method.GetParameters();
        var nullable = new NullabilityInfoContext();
        var values = new object?[parameters.Length];
        var policyValues = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        ProcedureBindingException? errors = null;
        var input = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in arguments)
            if (!input.TryAdd(pair.Key, pair.Value)) throw new ProcedureBindingException(pair.Key, "Duplicate input.");
        var complex = parameters.Where(p => !ContextType(p.ParameterType) && !Groups(p.Name ?? "")
            && !Simple(p.ParameterType) && Element(p.ParameterType) is null).ToArray();
        for (var i = 0; i < parameters.Length; i++)
        {
            var p = parameters[i];
            var t = p.ParameterType;
            var name = p.Name ?? "";
            if (ContextType(t) || Groups(name)) continue;
            try
            {
                var found = input.TryGetValue(name, out var value);
                if (!found && complex.Length == 1 && complex[0] == p && body is { } wholeBody)
                { found = true; value = wholeBody; }
                var allowsNull = Nullable.GetUnderlyingType(t) is not null
                    || !t.IsValueType && nullable.Create(p).ReadState == NullabilityState.Nullable;
                if (!found)
                {
                    if (p.HasDefaultValue) values[i] = p.DefaultValue;
                    else if (allowsNull) values[i] = null;
                    else throw new ProcedureBindingException(name, "A value is required.");
                }
                else
                {
                    try
                    {
                        if (value is null || value is JsonElement { ValueKind: JsonValueKind.Null })
                        {
                            if (!allowsNull)
                                throw new FormatException("Null is not allowed.");
                            values[i] = null;
                        }
                        else
                        {
                            if (Simple(t) && (value is JsonElement { ValueKind: JsonValueKind.Array }
                                || value is IEnumerable and not string && value is not string[]))
                                throw new FormatException("Only one value is allowed.");
                            if (value is string[] list && Element(t) is { } itemType)
                            {
                                var array = Array.CreateInstance(itemType, list.Length);
                                for (var index = 0; index < list.Length; index++)
                                    array.SetValue(ConvertText(list[index], itemType), index);
                                values[i] = array;
                            }
                            else
                            {
                                if (value is string[] repeated && Element(t) is null)
                                {
                                    if (repeated.Length != 1) throw new FormatException("Only one value is allowed.");
                                    value = repeated[0];
                                    if (value is null && !allowsNull) throw new FormatException("Null is not allowed.");
                                }
                                if (value is null || t.IsInstanceOfType(value)) values[i] = value;
                                else if (value is string text && Simple(t)) values[i] = ConvertText(text, t);
                                else
                                {
                                    var json = value is JsonElement element ? element.GetRawText() : JsonSerializer.Serialize(value, generation.Json);
                                    values[i] = JsonSerializer.Deserialize(json, t, generation.Json);
                                }
                            }
                        }
                    }
                    catch (Exception error) when (error is JsonException or FormatException or ArgumentException or NotSupportedException or OverflowException)
                    { throw new ProcedureBindingException(name, "The value is not valid for " + t.Name + "."); }
                }
                var bound = values[i];
                try
                {
                    policyValues[name] = bound switch
                    {
                        null => null,
                        Enum e => Convert.ChangeType(e, Enum.GetUnderlyingType(e.GetType())),
                        _ when Simple(t) => bound,
                        _ => Plain(JsonSerializer.SerializeToElement(bound, t, generation.Json))
                    };
                }
                catch (Exception error) when (error is JsonException or NotSupportedException)
                { throw new ProcedureBindingException(name, "The value cannot be represented for a policy."); }
            }
            catch (ProcedureBindingException error)
            {
                ProcedureBindingException.Add(ref errors, error.Field, error.Message);
            }
        }
        if (errors != null) throw errors;
        return new(type, method, values, policyValues);
    }

    internal Task<ProcedureResult> ExecuteAsync(ProcedureDefinition entry, CodeGeneration generation, ProcedureContext context,
        IReadOnlyDictionary<string, object?> arguments, int limit, CancellationToken ct)
        => ExecuteAsync(BindArguments(entry, generation, arguments, context.Body), generation, context, limit, ct);

    internal async Task<ProcedureResult> ExecuteAsync(BoundCall bound, CodeGeneration generation, ProcedureContext context,
        int limit, CancellationToken ct)
    {
        using var lease = generation.Acquire();
        var (type, method, inputs, _) = bound;
        var values = inputs.ToArray();
        var parameters = method.GetParameters();
        for (var i = 0; i < parameters.Length; i++)
        {
            var t = parameters[i].ParameterType;
            if (t == typeof(ProcedureContext)) values[i] = context;
            else if (t == typeof(CancellationToken)) values[i] = ct;
            else if (t == typeof(HttpContext)) values[i] = context.Http;
            else if (t == typeof(ClaimsPrincipal)) values[i] = context.Principal;
            else if (t == typeof(DataSourceUser)) values[i] = context.User;
            else if (Groups(parameters[i].Name ?? "")) values[i] = context.MemberGroupsCsv;
        }
        object? instance = null;
        try
        {
            instance = ActivatorUtilities.CreateInstance(services, type);
            object? result;
            try { result = method.Invoke(instance, values); }
            catch (TargetInvocationException error) when (error.InnerException is not null)
            { ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
            var returnsVoid = method.ReturnType == typeof(void) || method.ReturnType == typeof(Task) || method.ReturnType == typeof(ValueTask);
            if (result is Task task)
            {
                await task;
                result = returnsVoid ? null : task.GetType().GetProperty("Result")?.GetValue(task);
            }
            else if (result is ValueTask valueTask) { await valueTask; result = null; }
            else if (result is not null && result.GetType().IsGenericType && result.GetType().GetGenericTypeDefinition() == typeof(ValueTask<>))
            {
                var valueTaskAsTask = (Task)result.GetType().GetMethod("AsTask")!.Invoke(result, null)!;
                await valueTaskAsTask;
                result = valueTaskAsTask.GetType().GetProperty("Result")?.GetValue(valueTaskAsTask);
            }
            if (result is IResult custom)
            {
                if (context.Http is null || context.Method is "DATASOURCE" or "TEST" || context.DataSourceAlias is not null)
                    throw new InvalidOperationException("A custom HTTP result requires a direct HTTP request.");
                // A custom result may retain the procedure instance, so it must own its disposal.
                var wrapped = new OwnedResult(custom, instance, generation.Acquire());
                instance = null;
                return new([], new Dictionary<string, object?>(), false, Custom: wrapped);
            }
            var rows = new List<IReadOnlyDictionary<string, object?>>();
            bool sequence = false;
            void Add(object? item)
            {
                if (rows.Count >= limit) throw new ProcedureLimitException();
                var json = item is null ? JsonSerializer.SerializeToElement<object?>(null, generation.Json)
                    : JsonSerializer.SerializeToElement(item, item.GetType(), generation.Json);
                if (json.ValueKind == JsonValueKind.Object)
                    rows.Add(json.EnumerateObject().ToDictionary(p => p.Name, p => Plain(p.Value), StringComparer.OrdinalIgnoreCase));
                else rows.Add(new Dictionary<string, object?> { ["value"] = Plain(json) });
            }
            if (result is not null && Simple(result.GetType()))
                return new([], new Dictionary<string, object?>(), true,
                    Scalar: result.GetType().IsEnum ? Convert.ChangeType(result, Enum.GetUnderlyingType(result.GetType())) : result);
            if (result is not null)
            {
                var asyncType = result.GetType().GetInterfaces().FirstOrDefault(t => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>));
                if (asyncType is not null)
                {
                    sequence = true;
                    var collect = typeof(CSharpProcedureExecutor).GetMethod(nameof(CollectAsync), BindingFlags.Static | BindingFlags.NonPublic)!
                        .MakeGenericMethod(asyncType.GetGenericArguments()[0]);
                    try { await (Task)collect.Invoke(null, [result, (Action<object?>)Add, ct])!; }
                    catch (TargetInvocationException error) when (error.InnerException is not null)
                    { ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
                }
                else if (result is IEnumerable items && result is not string && result is not IDictionary
                    && !result.GetType().GetInterfaces().Any(t => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>)))
                { sequence = true; foreach (var item in items) { ct.ThrowIfCancellationRequested(); Add(item); } }
                else Add(result);
            }
            return new(rows, new Dictionary<string, object?>(), !returnsVoid, sequence);
        }
        finally { await DisposeAsync(instance); }
    }

    private static object? ConvertText(string text, Type type)
    {
        var target = Nullable.GetUnderlyingType(type) ?? type;
        if (target == typeof(string)) return text;
        if (target.IsEnum)
        {
            var parsed = Enum.Parse(target, text, true);
            if (!Enum.IsDefined(target, parsed) && !target.IsDefined(typeof(FlagsAttribute), false))
                throw new FormatException("Undefined enum value.");
            return parsed;
        }
        return System.ComponentModel.TypeDescriptor.GetConverter(target).ConvertFromInvariantString(text);
    }

    private static object? Plain(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.String => value.GetString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number when value.TryGetInt64(out var integer) => integer,
        JsonValueKind.Number when value.TryGetDecimal(out var number) => number,
        _ => value.Clone()
    };

    private static async Task CollectAsync<T>(IAsyncEnumerable<T> source, Action<object?> add, CancellationToken ct)
    { await foreach (var item in source.WithCancellation(ct)) add(item); }

    private static async ValueTask DisposeAsync(object? instance)
    {
        if (instance is IAsyncDisposable asyncDisposable) await asyncDisposable.DisposeAsync();
        else if (instance is IDisposable disposable) disposable.Dispose();
    }

    private sealed class OwnedResult(IResult result, object instance, IDisposable lease) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            try { await result.ExecuteAsync(httpContext); }
            finally { try { await DisposeAsync(instance); } finally { lease.Dispose(); } }
        }
    }
}
