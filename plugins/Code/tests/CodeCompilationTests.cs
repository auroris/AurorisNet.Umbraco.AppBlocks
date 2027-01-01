using System.Runtime.Loader;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Http;
using AurorisNet.AppBlocks.Code;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;
using AurorisNet.AppBlocks.Procedures;
using ProcedureBindingException = AurorisNet.AppBlocks.Procedures.ProcedureBindingException;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>
/// The C# folder compiled at run time with the Roslyn this test project references, as a site with the development-mode package has it:
/// the registries pick up compiled classes beside registered ones, a broken save keeps the last good classes, and a site without a
/// compiler compiles nothing.
/// </summary>
public sealed class CodeCompilationTests : IDisposable
{
    [Theory]
    [InlineData("AppBlocks:Code:CSharp", "false")]
    [InlineData("AppBlocks:EnableRuntimeCompilation", "false")]
    public void CompilerCanBeDisabledByConfiguration(string key, string value)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [key] = value }).Build();
        var availability = RoslynProbe.Check(config, NullLogger.Instance);
        Assert.False(availability.Available);
        Assert.Contains("turned off", availability.Reason!);
    }

    [Fact]
    public void ExplicitCSharpSettingOverridesLegacySwitch()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["AppBlocks:Code:CSharp"] = "true", ["AppBlocks:EnableRuntimeCompilation"] = "false"
        }).Build();
        Assert.True(RoslynProbe.Check(config, NullLogger.Instance).Available);
    }

    [Fact]
    public async Task ProcedurePolicyStarterCompilesAndRegistersAsExtensionPoint()
    {
        using var site = Site();
        await Write("Policies/SamplePolicy.cs", AurorisNet.AppBlocks.Code.Generation.CodeRecipes.Starter("procedurePolicy", "SamplePolicy"));
        var status = await site.GetRequiredService<CodeCompilation>().CompileAsync("starter", default);
        Assert.True(status.Succeeded, string.Join("\n", status.Diagnostics));
        Assert.Contains(status.Classes, c => c is { Type: "SiteCode.SamplePolicy", ExtensionPoint: "IProcedurePolicy" });
    }

    [Fact]
    public async Task ProcedureDiscoveryChecksRegisteredFileAndRoute()
    {
        using var site = Site();
        await Write("Procedures/Totals.cs", """
            public sealed record TotalRow(int Id, int? Count, System.DateOnly? DueDate);
            public sealed class Totals { public TotalRow Execute(int customerId) => new(customerId, null, null); }
            """);
        await Write("Procedures/Twins.cs", """
            namespace One { public sealed class Twin { public int Execute() => 1; } }
            namespace Two { public sealed class Twin { public int Execute() => 2; } }
            public sealed class Both { public int Execute() => 1; public Task<int> ExecuteAsync() => Task.FromResult(2); }
            """);
        var compilation = site.GetRequiredService<CodeCompilation>();
        Assert.True((await compilation.CompileAsync("test", default)).Succeeded);
        var definition = new ProcedureDefinition { Name = "Totals", Location = ProcedureLocation.CSharp,
            CodePath = "Procedures/Totals.cs", Route = "customers/:customerId", Method = ProcedureMethod.Get };
        var described = CSharpProcedureExecutor.Describe(definition, compilation.Serving);
        Assert.Equal(ParameterSource.Path, Assert.Single(described.Parameters).Source);
        Assert.Equal(["Int32", "Int32", "DateOnly"], described.Columns.Select(c => c.Kind));
        Assert.NotNull(described.SourceSha256);
        Assert.Contains("AB0204", Assert.Throws<InvalidOperationException>(() =>
            CSharpProcedureExecutor.Describe(definition with { Route = "customers/:missing" }, compilation.Serving)).Message);
        Assert.Contains("AB0201", Assert.Throws<InvalidOperationException>(() =>
            CSharpProcedureExecutor.Describe(definition with { CodePath = "Other.cs" }, compilation.Serving)).Message);
        // A name two classes share, or a class with two entry methods, has no single method to run.
        var twins = new ProcedureDefinition { Name = "Twin", Location = ProcedureLocation.CSharp, CodePath = "Procedures/Twins.cs" };
        Assert.Contains("AB0202", Assert.Throws<InvalidOperationException>(() => CSharpProcedureExecutor.Describe(twins, compilation.Serving)).Message);
        Assert.Contains("AB0203", Assert.Throws<InvalidOperationException>(() =>
            CSharpProcedureExecutor.Describe(twins with { Name = "Both" }, compilation.Serving)).Message);
    }

    [Fact]
    public async Task A_procedure_result_is_bounded_and_shaped_by_what_it_returns()
    {
        using var site = Site();
        await Write("Procedures/Shapes.cs", """
            public sealed record Line(int Id, string Name);
            public sealed class Listed { public IEnumerable<Line> Execute(int count) => Enumerable.Range(1, count).Select(i => new Line(i, "line " + i)); }
            public sealed class Streamed
            {
                public async IAsyncEnumerable<Line> ExecuteAsync(int count)
                {
                    for (var i = 1; i <= count; i++) { await Task.Yield(); yield return new Line(i, "line " + i); }
                }
            }
            public sealed class Counted { public ValueTask<int> ExecuteAsync(int count) => ValueTask.FromResult(count * 2); }
            public sealed class Quiet { public void Execute() { } }
            public sealed class Absent { public Line? Execute() => null; }
            """);
        var compilation = site.GetRequiredService<CodeCompilation>();
        var compiled = await compilation.CompileAsync("test", default);
        Assert.True(compiled.Succeeded, string.Join("\n", compiled.Diagnostics));
        var executor = new CSharpProcedureExecutor(site);
        ProcedureDefinition Entry(string name) => new() { Name = name, Location = ProcedureLocation.CSharp, CodePath = "Procedures/Shapes.cs" };
        async Task<AurorisNet.AppBlocks.Procedures.ProcedureResult> Run(string name, int limit, int? count = null)
        {
            await using var context = new ProcedureContext(name, new ClaimsPrincipal(), DataSourceUser.Anonymous, "GET",
                new Dictionary<string, string>(), null, null, (_, _) => throw new NotSupportedException());
            var arguments = new Dictionary<string, object?>();
            if (count is { } value) arguments["count"] = value;
            return await executor.ExecuteAsync(Entry(name), compilation.Serving, context, arguments, limit, default);
        }
        static JsonElement Items(object? shaped) => JsonSerializer.SerializeToElement(shaped).GetProperty("items");

        // A sequence, lazy or asynchronous, is a collection up to the row limit and a refusal one row past it.
        foreach (var name in new[] { "Listed", "Streamed" })
        {
            var three = await Run(name, limit: 3, count: 3);
            Assert.True(three.IsSequence);
            Assert.Equal(new object?[] { 1L, 2L, 3L }, three.Rows.Select(row => row["id"]));
            var (status, body) = ProcedureRunner.ShapePreview(Entry(name), three);
            Assert.Equal(200, status);
            Assert.Equal("line 3", Items(body)[2].GetProperty("name").GetString());
            await Assert.ThrowsAsync<ProcedureLimitException>(() => Run(name, limit: 2, count: 3));

            // An empty sequence is an empty collection, and a missing record only where the route answers with a single one.
            var none = await Run(name, limit: 2, count: 0);
            (status, body) = ProcedureRunner.ShapePreview(Entry(name), none);
            Assert.Equal(200, status);
            Assert.Equal(0, Items(body).GetArrayLength());
            Assert.Equal(404, ProcedureRunner.ShapePreview(Entry(name) with { Response = ProcedureResponse.Single }, none).Status);
            Assert.Equal(204, ProcedureRunner.ShapePreview(Entry(name) with { Response = ProcedureResponse.None }, three).Status);
        }

        // A single value is the body itself, a method that returns nothing has no body, and a null result is a missing record.
        var counted = await Run("Counted", limit: 1, count: 3);
        var scalar = ProcedureRunner.ShapePreview(Entry("Counted"), counted);
        Assert.Equal(200, scalar.Status);
        Assert.Equal(6, Assert.IsType<int>(scalar.Body));
        Assert.Equal(6, Items(ProcedureRunner.ShapePreview(Entry("Counted") with { Response = ProcedureResponse.Collection }, counted).Body)[0].GetInt32());
        var quiet = ProcedureRunner.ShapePreview(Entry("Quiet"), await Run("Quiet", limit: 1));
        Assert.Equal(204, quiet.Status);
        Assert.Null(quiet.Body);
        Assert.Equal(404, ProcedureRunner.ShapePreview(Entry("Absent"), await Run("Absent", limit: 1)).Status);
    }

    [Fact]
    public async Task ProcedureBindingValidatesNullsRepeatedValuesAndNestedObjects()
    {
        using var site = Site();
        await Write("Procedures/Orders.cs", """
            public sealed record Payload(string Name, int Count);
            public sealed class Orders {
                public object Execute(string required, Payload payload, int[] ids, string? optional = null) => new { required };
            }
            """);
        await Write("Procedures/Single.cs", "public sealed class Single { public object Execute(Payload payload) => payload; }");
        await Write("Procedures/Wrong.cs", "public sealed class Wrong { public void Execute(int ab_member_groups) {} }");
        var compilation = site.GetRequiredService<CodeCompilation>();
        Assert.True((await compilation.CompileAsync("test", default)).Succeeded);
        var generation = compilation.Serving;
        var entry = new ProcedureDefinition { Name = "Orders", Location = ProcedureLocation.CSharp,
            CodePath = "Procedures/Orders.cs", Method = ProcedureMethod.Post, Route = "orders" };
        var payload = JsonSerializer.SerializeToElement(new { name = "Widget", count = 3 });
        Dictionary<string, object?> args = new() { ["required"] = "yes", ["payload"] = payload, ["ids"] = new[] { "1", "2" } };
        var bound = CSharpProcedureExecutor.BindArguments(entry, generation, args, null);
        Assert.Equal(new[] { 1, 2 }, Assert.IsType<int[]>(bound.Values[2]));
        Assert.Null(bound.Values[3]);
        Assert.Equal("Widget", Assert.IsType<JsonElement>(bound.PolicyArguments["payload"]).GetProperty("name").GetString());
        Assert.False(bound.PolicyArguments["payload"]!.GetType().Assembly.IsCollectible);
        args["required"] = null;
        Assert.Equal("required", Assert.Throws<ProcedureBindingException>(() =>
            CSharpProcedureExecutor.BindArguments(entry, generation, args, null)).Field);
        args["required"] = new[] { "one", "two" };
        Assert.Equal("required", Assert.Throws<ProcedureBindingException>(() =>
            CSharpProcedureExecutor.BindArguments(entry, generation, args, null)).Field);
        args["required"] = "yes";
        args["payload"] = JsonSerializer.SerializeToElement<object?>(null);
        Assert.Equal("payload", Assert.Throws<ProcedureBindingException>(() =>
            CSharpProcedureExecutor.BindArguments(entry, generation, args, null)).Field);
        var single = entry with { Name = "Single", CodePath = "Procedures/Single.cs" };
        var whole = CSharpProcedureExecutor.BindArguments(single, generation, new Dictionary<string, object?>(), payload);
        Assert.Equal("Widget", Assert.IsType<JsonElement>(whole.PolicyArguments["payload"]).GetProperty("name").GetString());
        var wrong = entry with { Name = "Wrong", CodePath = "Procedures/Wrong.cs" };
        Assert.Contains("AB0205", Assert.Throws<InvalidOperationException>(() =>
            CSharpProcedureExecutor.Describe(wrong, generation)).Message);
    }

    [Fact]
    public async Task CustomHttpResultsAreRefusedForDataSourcesEvenWithAnHttpContext()
    {
        using var site = Site();
        await Write("Procedures/Custom.cs", "public sealed class Custom { public IResult Execute() => Results.Ok(); }");
        var compilation = site.GetRequiredService<CodeCompilation>();
        Assert.True((await compilation.CompileAsync("test", default)).Succeeded);
        var entry = new ProcedureDefinition { Name = "Custom", Location = ProcedureLocation.CSharp, CodePath = "Procedures/Custom.cs" };
        await using var context = new ProcedureContext("Custom", new ClaimsPrincipal(), DataSourceUser.Anonymous, "DATASOURCE",
            new Dictionary<string, string>(), new DefaultHttpContext(), null, (_, _) => throw new NotSupportedException());
        var executor = new CSharpProcedureExecutor(site);
        await Assert.ThrowsAsync<InvalidOperationException>(() => executor.ExecuteAsync(entry, compilation.Serving, context,
            new Dictionary<string, object?>(), 10, default));
    }

    [Fact]
    public async Task A_generation_that_bound_and_executed_a_procedure_is_collectible()
    {
        await Write("Procedures/Orders.cs", """
            public enum Choice { First, Second }
            public sealed record Payload(string Name, Choice Choice);
            public sealed class Orders {
                public Payload Execute(Payload input, Choice choice) => input with { Choice = choice };
            }
            """);
        var site = Site();
        var compilation = site.GetRequiredService<CodeCompilation>();
        Assert.True((await compilation.CompileAsync("test", default)).Succeeded);
        var previous = await BindAndExecuteProcedure(site, compilation);
        // Give the serializer's reflection accessors time to expire, then exercise a fresh generation.
        await Task.Delay(TimeSpan.FromMilliseconds(1250), TestContext.Current.CancellationToken);
        Assert.True((await compilation.CompileAsync("replace", default, force: true)).Succeeded);
        await BindAndExecuteProcedure(site, compilation);
        for (var i = 0; i < 10 && previous.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        Assert.False(previous.IsAlive);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> BindAndExecuteProcedure(ServiceProvider site, CodeCompilation compilation)
    {
        var generation = compilation.Serving;
        var entry = new ProcedureDefinition { Name = "Orders", Location = ProcedureLocation.CSharp, CodePath = "Procedures/Orders.cs" };
        var arguments = new Dictionary<string, object?> {
            ["input"] = JsonSerializer.SerializeToElement(new { name = "Widget", choice = 0 }), ["choice"] = "Second"
        };
        var bound = CSharpProcedureExecutor.BindArguments(entry, generation, arguments, null);
        Assert.Equal("choice", Assert.Throws<ProcedureBindingException>(() => CSharpProcedureExecutor.BindArguments(entry, generation,
            new Dictionary<string, object?> { ["input"] = arguments["input"], ["choice"] = "99" }, null)).Field);
        await using var context = new ProcedureContext("Orders", new ClaimsPrincipal(), DataSourceUser.Anonymous, "DATASOURCE",
            new Dictionary<string, string>(), null, null, (_, _) => throw new NotSupportedException());
        var result = await new CSharpProcedureExecutor(site).ExecuteAsync(bound, generation, context, 10, default);
        Assert.Single(result.Rows);
        return new WeakReference(generation.Context!);
    }
    /// <summary>A service a compiled class takes in its constructor, to show they are made with injection.</summary>
    public sealed class Greeting { public string Text => "made by injection"; }

    private readonly string root = Path.Combine(SiteDiagnostics.CreateTempSubdirectory("code-compilation-").FullName, "Code");
    private readonly List<ServiceProvider> providers = [];
    private readonly CapturedLog log = new();

    public void Dispose()
    {
        foreach (var provider in providers) provider.Dispose();
        try { Directory.Delete(Path.GetDirectoryName(root)!, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private ServiceProvider Site(bool compiler = true)
    {
        var collection = new ServiceCollection();
        collection.AddLogging(builder => builder.AddProvider(log));
        collection.AddSingleton<Greeting>();
        collection.AddSingleton(provider => new CodeCompilation(new CodeFolder(root), compiler ? new RoslynCompiler() : null,
            provider.GetRequiredService<IServiceScopeFactory>(), provider.GetRequiredService<ILogger<CodeCompilation>>()));
        collection.AddScoped<CompiledTypes>();
        collection.AddScoped<ICompiledTypes>(services => services.GetRequiredService<CompiledTypes>());
        collection.AddScoped<IFormResource, SiteOrders>();
        collection.AddScoped<IDataSourceHandler, SiteRules>();
        collection.AddScoped<IBindVariableProvider, SiteProvider>();
        collection.AddScoped<IDataSourcePolicy, CompiledDataSourcePolicies>();
        collection.AddScoped<FormResourceRegistry>();
        collection.AddScoped<DataSourceHandlers>();
        collection.AddScoped<BindVariableProviders>();
        var provider = collection.BuildServiceProvider();
        providers.Add(provider);
        return provider;
    }

    private async Task Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, path))!);
        await File.WriteAllTextAsync(Path.Combine(root, path), text);
    }

    private const string Classes = """
        using System.ComponentModel.DataAnnotations;
        using System.Text.Json;
        using AurorisNet.AppBlocks.DataSources;
        using AurorisNet.AppBlocks.Forms;
        using AurorisNet.AppBlocks.Tests;

        namespace Site.Code;

        public sealed class OrderRules(CodeCompilationTests.Greeting greeting) : IDataSourceHandler
        {
            public string Alias => "orders.rules";
            public string Made => greeting.Text;
        }

        public sealed record NoteInput
        {
            [Required, MaxLength(20)] public string? Title { get; init; }
            public string[]? Tags { get; init; }
            [System.Text.Json.Serialization.JsonPropertyName("external_code"), MaxLength(2)] public string? Code { get; init; }
        }

        public sealed class Notes : FormResource<NoteInput, NoteInput>
        {
            public override string Alias => "notes";
            public override IReadOnlyList<FormField> Fields => [new("title", "Title", "text", Required: true, MaxLength: 20)];
            public override Task<FormResult> InitializeAsync(FormExecutionContext context, CancellationToken ct) => Task.FromResult(FormResult.Missing());
            public override Task<FormResult> LoadAsync(string key, FormExecutionContext context, CancellationToken ct) => Task.FromResult(FormResult.Missing());
            public override Task<FormResult> DeleteAsync(string key, string? checksum, FormExecutionContext context, CancellationToken ct) => Task.FromResult(FormResult.Denied());
            protected override Task<FormResult> CreateAsync(NoteInput input, FormExecutionContext context, CancellationToken ct)
                => Task.FromResult(FormResult.Ok(new FormRecord("1", "1", new Dictionary<string, object?> { ["title"] = input.Title }, new())));
            protected override Task<FormResult> UpdateAsync(string key, NoteInput input, string? checksum, FormExecutionContext context, CancellationToken ct)
                => Task.FromResult(FormResult.Denied());
        }

        public sealed class NoDeletes : IDataSourcePolicy
        {
            public ValueTask<bool> IsAllowedAsync(DataSourceRequest request, CancellationToken ct) => ValueTask.FromResult(request.Action != DataSourceAction.Delete);
        }

        public sealed class Tenant : IBindVariableProvider
        {
            public ValueTask<IReadOnlyDictionary<string, object?>?> ResolveAsync(FormExecutionContext context, CancellationToken ct)
                => ValueTask.FromResult<IReadOnlyDictionary<string, object?>?>(new Dictionary<string, object?> { ["tenant"] = "compiled", ["shared"] = "compiled" });
        }
        """;

    [Fact]
    public async Task The_registries_offer_compiled_classes_made_with_injection()
    {
        await Write("Orders/Classes.cs", Classes);
        var site = Site();
        var status = await site.GetRequiredService<CodeCompilation>().CompileAsync("test", default);
        Assert.True(status.Succeeded, string.Join("\n", status.Diagnostics));
        Assert.Equal(1, status.Generation);
        Assert.Contains(status.Classes, c => c is { Type: "Site.Code.OrderRules", ExtensionPoint: "IDataSourceHandler", Alias: "orders.rules", File: "Orders/Classes.cs", Line: 9 });

        using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var handler = services.GetRequiredService<DataSourceHandlers>().Find("orders.rules");
        Assert.NotNull(handler);
        Assert.True(AssemblyLoadContext.GetLoadContext(handler.GetType().Assembly)!.IsCollectible);
        Assert.Equal("made by injection", handler.GetType().GetProperty("Made")!.GetValue(handler));
        Assert.NotNull(services.GetRequiredService<DataSourceHandlers>().Find("site.rules"));

        var registry = services.GetRequiredService<FormResourceRegistry>();
        Assert.Contains("notes", registry.RegisteredResources.Keys);
        var notes = await registry.FindAsync("notes");
        var context = new FormExecutionContext(new ClaimsPrincipal(new ClaimsIdentity()), Guid.NewGuid(), Guid.NewGuid(), "1");
        var created = await notes!.CreateAsync(JsonDocument.Parse("""{"title":"Hello"}""").RootElement, context, default);
        Assert.Equal(200, created.Status);
        Assert.Equal("Hello", created.Record!.Values["title"]);
        var invalid = await notes.CreateAsync(JsonDocument.Parse("""{"title":""}""").RootElement, context, default);
        Assert.Equal(422, invalid.Status);
        Assert.Contains("title", invalid.Errors!.Keys);
        var renamed = await notes.CreateAsync(JsonSerializer.SerializeToElement(new { title = "Hi", external_code = "123" }), context, default);
        Assert.Contains("external_code", renamed.Errors!.Keys);
        var unknown = await notes.UpdateAsync("1", JsonSerializer.SerializeToElement(new { extra = true }), null, context, default);
        Assert.Equal(422, unknown.Status);
        Assert.Equal("The form does not accept the property 'extra' at $.extra.", Assert.Single(unknown.Errors!["extra"]));
        var wrongType = await notes.CreateAsync(JsonSerializer.SerializeToElement(new { title = 27 }), context, default);
        Assert.Equal(422, wrongType.Status);
        Assert.Equal("The value at $.title has an invalid type or format.", Assert.Single(wrongType.Errors!["title"]));
        var nested = await notes.CreateAsync(JsonSerializer.SerializeToElement(new { title = "Hi", tags = new[] { 27 } }), context, default);
        Assert.Equal("The value at $.tags[0] has an invalid type or format.", Assert.Single(nested.Errors!["tags"]));
        var dotted = await notes.CreateAsync(JsonSerializer.SerializeToElement(new Dictionary<string, int> { ["a.b"] = 1 }), context, default);
        Assert.Contains("property 'a.b'", Assert.Single(dotted.Errors!["a.b"]));

        var policies = services.GetServices<IDataSourcePolicy>().ToArray();
        DataSourceRequest Request(DataSourceAction action) => new("orders", action, DataSourceUser.Anonymous, context, null, null, null);
        Assert.True(await policies.Single().IsAllowedAsync(Request(DataSourceAction.Create), default));
        Assert.False(await policies.Single().IsAllowedAsync(Request(DataSourceAction.Delete), default));

        var values = await services.GetRequiredService<BindVariableProviders>().ResolveAsync(context, default);
        Assert.Equal("compiled", values["tenant"]);
        Assert.Equal("site", values["shared"]);
    }

    [Fact]
    public async Task A_generation_that_bound_and_validated_a_form_is_collectible()
    {
        await Write("Orders/Classes.cs", Classes);
        var site = Site();
        var compilation = site.GetRequiredService<CodeCompilation>();
        Assert.True((await compilation.CompileAsync("test", default)).Succeeded);
        var previous = await ValidateGeneration(site, compilation);
        // System.Text.Json expires its reflection accessors on a subsequent metadata lookup after one second.
        // Exercise that lookup by binding the next generation, as a site does after a successful recompile.
        await Task.Delay(TimeSpan.FromMilliseconds(1250), TestContext.Current.CancellationToken);
        Assert.True((await compilation.CompileAsync("replace", default, force: true)).Succeeded);
        await ValidateGeneration(site, compilation);
        for (var i = 0; i < 10 && previous.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        Assert.False(previous.IsAlive);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> ValidateGeneration(ServiceProvider site, CodeCompilation compilation)
    {
        using var scope = site.CreateScope();
        var notes = await scope.ServiceProvider.GetRequiredService<FormResourceRegistry>().FindAsync("notes");
        using var input = JsonDocument.Parse("{}");
        var result = await notes!.CreateAsync(input.RootElement, new(new ClaimsPrincipal(), Guid.Empty, Guid.Empty, "1"), default);
        Assert.Contains("title", result.Errors!.Keys);
        return new WeakReference(compilation.Serving.Context!);
    }

    [Fact]
    public async Task Code_compiled_into_the_site_keeps_its_alias_and_the_clash_is_reported()
    {
        await Write("Clash.cs", """
            using AurorisNet.AppBlocks.DataSources;
            namespace Site.Code;

            public sealed class Rules : IDataSourceHandler
            {
                public string Alias => "site.rules";
            }

            public sealed class Spaced : IDataSourceHandler
            {
                public string Alias => "not an alias";
            }

            internal sealed class Hidden : IDataSourceHandler
            {
                public string Alias => "hidden.rules";
            }
            """);
        var site = Site();
        var status = await site.GetRequiredService<CodeCompilation>().CompileAsync("test", default);
        Assert.True(status.Succeeded);
        Assert.Contains(status.Diagnostics, d => d is { Id: "AB0004", File: "Clash.cs", Line: 4, Severity: "error" } && d.Message.Contains("site.rules"));
        Assert.Contains(status.Diagnostics, d => d is { Id: "AB0003", File: "Clash.cs", Line: 9 });
        Assert.Contains(status.Diagnostics, d => d is { Id: "AB0001", File: "Clash.cs", Line: 14 });
        Assert.Empty(status.Classes);

        using var scope = site.CreateScope();
        var handlers = scope.ServiceProvider.GetRequiredService<DataSourceHandlers>();
        Assert.IsType<SiteRules>(handlers.Find("site.rules"));
        Assert.Equal(["site.rules"], handlers.All.Keys);
    }

    [Fact]
    public async Task A_class_that_cannot_be_made_or_repeats_an_alias_is_reported_and_left_out()
    {
        await Write("Rules.cs", """
            using AurorisNet.AppBlocks.DataSources;
            namespace Site.Code;

            public sealed class Broken : IDataSourceHandler
            {
                public Broken() => throw new System.InvalidOperationException("The rules table is missing.");
                public string Alias => "orders.broken";
            }

            public sealed class First : IDataSourceHandler
            {
                public string Alias => "orders.rules";
            }

            public sealed class Second : IDataSourceHandler
            {
                public string Alias => "orders.rules";
            }
            """);
        var site = Site();
        var status = await site.GetRequiredService<CodeCompilation>().CompileAsync("test", default);
        Assert.True(status.Succeeded);
        var broken = Assert.Single(status.Diagnostics, d => d.Id == "AB0002");
        Assert.Equal(("Rules.cs", 4, CodeDiagnostic.Error), (broken.File, broken.Line, broken.Severity));
        Assert.Contains("The rules table is missing.", broken.Message);
        Assert.Contains(status.Diagnostics, d => d is { Id: "AB0005", File: "Rules.cs", Line: 15 } && d.Message.Contains("Second"));
        Assert.Equal("Site.Code.First", Assert.Single(status.Classes).Type);

        using var scope = site.CreateScope();
        var handlers = scope.ServiceProvider.GetRequiredService<DataSourceHandlers>();
        Assert.Equal(["orders.rules", "site.rules"], handlers.All.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("Site.Code.First", handlers.Find("orders.rules")!.GetType().FullName);
    }

    [Fact]
    public async Task Files_past_the_folders_limit_are_left_out_with_a_warning_and_the_rest_compile()
    {
        await Write("A.cs", "namespace Site.Code;\npublic sealed class A : AurorisNet.AppBlocks.DataSources.IDataSourceHandler { public string Alias => \"orders.a\"; }\n");
        await Write("B.cs", "namespace Site.Code;\npublic sealed class B : AurorisNet.AppBlocks.DataSources.IDataSourceHandler { public string Alias => \"orders.b\"; }\n");
        var site = Site();
        using var compilation = new CodeCompilation(new CodeFolder(root, CodeFolder.MaxFileBytes, maxFiles: 1), new RoslynCompiler(),
            site.GetRequiredService<IServiceScopeFactory>(), site.GetRequiredService<ILogger<CodeCompilation>>());
        var status = await compilation.CompileAsync("test", default);
        Assert.True(status.Succeeded);
        var skipped = Assert.Single(status.Diagnostics, d => d.Id == "AB0102");
        Assert.Equal(("B.cs", CodeDiagnostic.Warning), (skipped.File, skipped.Severity));
        Assert.Equal("Site.Code.A", Assert.Single(status.Classes).Type);
    }

    // The editor saves no path of more than eight names, so a deeper file is one somebody copied onto the disk. It is not compiled,
    // and without a word in the log nothing would say why its class never appears.
    [Fact]
    public async Task A_folder_below_the_depth_the_folder_reads_is_left_out_and_the_log_names_it_once()
    {
        const string source = "namespace Site.Code;\npublic sealed class {0} : AurorisNet.AppBlocks.DataSources.IDataSourceHandler {{ public string Alias => \"orders.{1}\"; }}\n";
        await Write("Rules.cs", string.Format(source, "Rules", "rules"));
        var levels = Enumerable.Range(1, CodeFolder.MaxDepth).Select(level => "L" + level).ToArray();
        Directory.CreateDirectory(Path.Combine([root, .. levels]));
        var compilation = Site().GetRequiredService<CodeCompilation>();
        (LogLevel Level, string Category, string Message)[] Unread() => log.Entries.Where(entry => entry.Message.Contains("does not read", StringComparison.Ordinal)).ToArray();

        // An empty folder at the limit holds nothing to miss.
        Assert.True((await compilation.CompileAsync("test", default)).Succeeded);
        Assert.Empty(Unread());

        await Write(string.Join('/', levels) + "/TooDeep.cs", string.Format(source, "TooDeep", "deep"));
        var status = await compilation.CompileAsync("test", default);
        Assert.True(status.Succeeded);
        Assert.Equal("Site.Code.Rules", Assert.Single(status.Classes).Type);
        var warning = Assert.Single(Unread());
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains(Path.Combine(root, string.Join('/', levels)), warning.Message);
        Assert.Contains($"at most {CodeFolder.MaxDepth} deep", warning.Message);

        // The folder is read again on every compile; the warning is not repeated while the folder stays.
        await Write("Rules.cs", string.Format(source, "Rules", "rules.changed"));
        Assert.True((await compilation.CompileAsync("test", default)).Succeeded);
        Assert.True((await compilation.CompileAsync("test", default, force: true)).Succeeded);
        Assert.Single(Unread());

        // Gone and copied in again, it is said again.
        File.Delete(Path.Combine([root, .. levels, "TooDeep.cs"]));
        Assert.True((await compilation.CompileAsync("test", default, force: true)).Succeeded);
        await Write(string.Join('/', levels) + "/TooDeep.cs", string.Format(source, "TooDeep", "deep"));
        Assert.True((await compilation.CompileAsync("test", default, force: true)).Succeeded);
        Assert.Equal(2, Unread().Length);
    }

    [Fact]
    public async Task The_health_check_reports_a_folder_that_cannot_run_or_does_not_compile()
    {
        const string rules = "namespace Site.Code;\npublic sealed class Rules : AurorisNet.AppBlocks.DataSources.IDataSourceHandler { public string Alias => \"orders.rules\"; }\n";
        var withoutCompiler = new CodeHealthContributor(Site(compiler: false).GetRequiredService<CodeCompilation>());
        Assert.Empty(await withoutCompiler.ProblemsAsync(default));
        await Write("Rules.cs", rules);
        Assert.Equal(["C# compiler unavailable."], await withoutCompiler.ProblemsAsync(default));

        var compilation = Site().GetRequiredService<CodeCompilation>();
        var health = new CodeHealthContributor(compilation);
        Assert.Empty(await health.ProblemsAsync(default));
        Assert.True((await compilation.CompileAsync("test", default)).Succeeded);
        Assert.Empty(await health.ProblemsAsync(default));
        await Write("Rules.cs", rules + "class Broken { int Value => 1 }\n");
        Assert.False((await compilation.CompileAsync("test", default)).Succeeded);
        Assert.StartsWith("Compilation failed.", Assert.Single(await health.ProblemsAsync(default)));
        await Write("Rules.cs", rules);
        Assert.True((await compilation.CompileAsync("test", default)).Succeeded);
        Assert.Empty(await health.ProblemsAsync(default));
    }

    private const string RefuseAll = """
        using AurorisNet.AppBlocks.DataSources;
        namespace Site.Code;
        public sealed class RefuseAll : IDataSourcePolicy
        {
            public ValueTask<bool> IsAllowedAsync(DataSourceRequest request, CancellationToken ct) => ValueTask.FromResult(false);
        }
        """;

    private static async Task<bool> Allowed(ServiceProvider site)
    {
        using var scope = site.CreateScope();
        var context = new FormExecutionContext(new ClaimsPrincipal(new ClaimsIdentity()), Guid.NewGuid(), Guid.NewGuid(), "1");
        return await scope.ServiceProvider.GetServices<IDataSourcePolicy>().Single()
            .IsAllowedAsync(new("orders", DataSourceAction.Query, DataSourceUser.Anonymous, context, null, null, null), default);
    }

    [Theory]
    [InlineData("public Policy(System.Data.IDbConnection missing) { }", "Unable to resolve service")]
    [InlineData("public Policy() => throw new System.InvalidOperationException(\"The rules table is missing.\");", "The rules table is missing.")]
    public async Task An_access_policy_that_cannot_be_constructed_refuses_every_operation(string constructor, string reason)
    {
        string Source(string body) => $$"""
            using AurorisNet.AppBlocks.DataSources;
            namespace Site.Code;
            public sealed class Policy : IDataSourcePolicy
            {
                {{body}}
                public ValueTask<bool> IsAllowedAsync(DataSourceRequest request, CancellationToken ct) => ValueTask.FromResult(true);
            }
            """;
        await Write("Policy.cs", Source(constructor));
        var site = Site();
        var compilation = site.GetRequiredService<CodeCompilation>();
        var status = await compilation.CompileAsync("test", default);
        Assert.True(status.Succeeded, string.Join("\n", status.Diagnostics));
        Assert.False(await Allowed(site));
        var problem = Assert.Single(status.Diagnostics, d => d.Id == "AB0002").Message;
        Assert.Contains("Every data source operation is refused", problem);
        Assert.Contains(reason, problem);
        Assert.Contains(problem, await new CodeHealthContributor(compilation).ProblemsAsync(default));
        Assert.Contains(log.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains(problem, StringComparison.Ordinal));
        Assert.Contains(log.Entries, entry => entry.Level == LogLevel.Error && entry.Message.StartsWith("Query on the data source orders was refused", StringComparison.Ordinal));

        await Write("Policy.cs", Source(""));
        Assert.True((await compilation.CompileAsync("test", default)).Succeeded);
        Assert.True(await Allowed(site));
        Assert.Empty(await new CodeHealthContributor(compilation).ProblemsAsync(default));
    }

    [Theory]
    [InlineData(RefuseAll)]
    // The policy's own declaration is what does not compile.
    [InlineData("public sealed clas Broken : AurorisNet.AppBlocks.DataSources.IScopedDataSourcePolicy { }")]
    // A policy through a base class of the site's.
    [InlineData("public sealed class Tenants(int[] ids) : SiteTenantPolicy(ids) { }")]
    public async Task A_folder_that_never_compiled_refuses_while_it_holds_an_access_policy(string policy)
    {
        await Write("Policy.cs", policy);
        await Write("Broken.cs", "class Broken { int Value => 1 }");
        var site = Site();
        var compilation = site.GetRequiredService<CodeCompilation>();
        await compilation.StartAsync(default);
        // The first request waits for the startup compilation, and is refused by what came of it.
        Assert.False(await Allowed(site));
        const string expected = "Policy.cs holds an access policy that is not compiled. Every data source operation is refused";
        Assert.Contains(compilation.Status.Diagnostics, d => d is { Id: "AB0006", File: "Policy.cs" } && d.Message.StartsWith(expected, StringComparison.Ordinal));
        Assert.Contains(await new CodeHealthContributor(compilation).ProblemsAsync(default), line => line.StartsWith(expected, StringComparison.Ordinal));
        Assert.Contains(log.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains(expected, StringComparison.Ordinal));

        // A working build decides by what it holds.
        File.Delete(Path.Combine(root, "Broken.cs"));
        await Write("Policy.cs", "class Nothing { }");
        Assert.True((await compilation.CompileAsync("test", default)).Succeeded);
        Assert.True(await Allowed(site));
        await compilation.StopAsync(default);
    }

    [Fact]
    public async Task A_folder_without_a_policy_refuses_nothing_when_it_does_not_compile()
    {
        await Write("Broken.cs", "class Broken { int Value => 1 } // ApplicationAccessPolicy is no policy of the folder's.");
        var site = Site();
        Assert.False((await site.GetRequiredService<CodeCompilation>().CompileAsync("test", default)).Succeeded);
        Assert.True(await Allowed(site));
    }

    [Fact]
    public async Task A_failed_edit_keeps_the_last_policies_that_compiled()
    {
        await Write("Policy.cs", RefuseAll.Replace("FromResult(false)", "FromResult(request.Action == DataSourceAction.Query)"));
        var site = Site();
        var compilation = site.GetRequiredService<CodeCompilation>();
        Assert.True((await compilation.CompileAsync("test", default)).Succeeded);
        Assert.True(await Allowed(site));
        await Write("Policy.cs", RefuseAll + "\nclass Broken { int Value => 1 }");
        Assert.False((await compilation.CompileAsync("test", default)).Succeeded);
        Assert.True(await Allowed(site));
        Assert.StartsWith("Compilation failed.", Assert.Single(await new CodeHealthContributor(compilation).ProblemsAsync(default)));
    }

    [Fact]
    public async Task A_policy_in_a_site_without_a_compiler_or_in_a_file_left_out_refuses()
    {
        await Write("Policy.cs", RefuseAll);
        var site = Site(compiler: false);
        var compilation = site.GetRequiredService<CodeCompilation>();
        await compilation.StartAsync(default);
        Assert.False(await Allowed(site));
        Assert.Contains(await new CodeHealthContributor(compilation).ProblemsAsync(default), line => line.Contains("Every data source operation is refused", StringComparison.Ordinal));
        // Nothing watches a folder that cannot compile; the health check looks again.
        File.Delete(Path.Combine(root, "Policy.cs"));
        Assert.Empty(await new CodeHealthContributor(compilation).ProblemsAsync(default));
        Assert.True(await Allowed(site));
        await Write("Policy.cs", RefuseAll);
        await compilation.StartAsync(default);
        Assert.False(await Allowed(site));
        Directory.Delete(root, recursive: true);
        Assert.Empty(await new CodeHealthContributor(compilation).ProblemsAsync(default));
        Assert.True(await Allowed(site));

        await Write("Policy.cs", RefuseAll + "\n// " + new string('x', CodeFolder.MaxFileBytes));
        await Write("Rules.cs", "namespace Site.Code;\npublic sealed class Rules : AurorisNet.AppBlocks.DataSources.IDataSourceHandler { public string Alias => \"orders.rules\"; }\n");
        var compiling = Site();
        var status = await compiling.GetRequiredService<CodeCompilation>().CompileAsync("test", default);
        Assert.True(status.Succeeded);
        Assert.Contains(status.Diagnostics, d => d is { Id: "AB0006", File: "Policy.cs" });
        Assert.False(await Allowed(compiling));
    }

    [Fact]
    public async Task A_missing_AppBlocks_namespace_names_the_new_prefix()
    {
        await Write("Legacy.cs", """
            using AppBlocks.DataSources;
            namespace Site.Code;
            public sealed class Orders : IDataSourceHandler { public string Alias => "orders"; }
            """);
        await Write("Unrelated.cs", "using SomeOtherNamespace; class Unrelated { }");
        var result = await Site().GetRequiredService<CodeCompilation>().CompileAsync("test", default);
        Assert.False(result.Succeeded);
        var hint = Assert.Single(result.Diagnostics, error => error.File == "Legacy.cs" && error.Message.Contains("AurorisNet.AppBlocks"));
        Assert.Equal(1, hint.Line);
        Assert.Contains(hint.Id, new[] { "CS0234", "CS0246" });
        var unrelated = Assert.Single(result.Diagnostics, error => error.IsError && error.File == "Unrelated.cs");
        Assert.DoesNotContain("AurorisNet.AppBlocks", unrelated.Message);
    }

    [Fact]
    public async Task A_save_that_does_not_compile_keeps_the_last_good_classes_serving()
    {
        await Write("Rules.cs", """
            namespace Site.Code;
            public sealed class Rules : AurorisNet.AppBlocks.DataSources.IDataSourceHandler { public string Alias => "orders.rules"; }
            """);
        var site = Site();
        var compilation = site.GetRequiredService<CodeCompilation>();
        Assert.True((await compilation.CompileAsync("test", default)).Succeeded);

        await Write("Broken.cs", "namespace Site.Code;\n\npublic sealed class Broken\n{\n    public int Value => 1\n}\n");
        await Write("Other.cs", "class Other { int Value => 2 }");
        var broken = await compilation.CompileAsync("test", default);
        Assert.False(broken.Succeeded);
        var error = Assert.Single(broken.Diagnostics, d => d.IsError && d.File == "Broken.cs");
        Assert.Equal(("Broken.cs", 5, 26, "CS1002"), (error.File, error.Line, error.Column, error.Id));
        Assert.Equal(2, broken.Diagnostics.Count(d => d.IsError));
        foreach (var diagnostic in broken.Diagnostics.Where(d => d.IsError))
            Assert.Contains(log.Entries, entry => entry.Level == LogLevel.Error &&
                entry.Message == $"{Path.Combine(root, diagnostic.File!)}({diagnostic.Line},{diagnostic.Column}): error {diagnostic.Id}: {diagnostic.Message}");
        Assert.Equal(1, broken.Generation);
        Assert.Equal(1, compilation.Serving.Number);
        using (var scope = site.CreateScope())
            Assert.NotNull(scope.ServiceProvider.GetRequiredService<DataSourceHandlers>().Find("orders.rules"));
        Assert.Same(broken, await compilation.CompileAsync("unchanged", default));

        File.Delete(Path.Combine(root, "Other.cs"));
        await Write("Broken.cs", "namespace Site.Code;\npublic sealed class Fixed : AurorisNet.AppBlocks.DataSources.IDataSourceHandler { public string Alias => \"orders.fixed\"; }\n");
        var fixedStatus = await compilation.CompileAsync("test", default);
        Assert.True(fixedStatus.Succeeded);
        Assert.Equal(2, fixedStatus.Generation);
        using (var scope = site.CreateScope())
            Assert.Equal(["orders.fixed", "orders.rules", "site.rules"], scope.ServiceProvider.GetRequiredService<DataSourceHandlers>().All.Keys.Order(StringComparer.Ordinal));

        File.Delete(Path.Combine(root, "Rules.cs"));
        File.Delete(Path.Combine(root, "Broken.cs"));
        Assert.Equal(0, (await compilation.CompileAsync("test", default)).Generation);
        using (var scope = site.CreateScope())
            Assert.Equal(["site.rules"], scope.ServiceProvider.GetRequiredService<DataSourceHandlers>().All.Keys);
    }

    [Fact]
    public async Task A_file_too_large_is_left_out_with_a_warning_and_the_rest_compile()
    {
        await Write("Rules.cs", "namespace Site.Code;\npublic sealed class Rules : AurorisNet.AppBlocks.DataSources.IDataSourceHandler { public string Alias => \"orders.rules\"; }\n");
        await Write("Réservations/Order Form.cs", "namespace Site.Code;\npublic sealed class Bookings : AurorisNet.AppBlocks.DataSources.IDataSourceHandler { public string Alias => \"orders.bookings\"; }\n");
        await Write("Huge.cs", "// " + new string('x', CodeFolder.MaxFileBytes) + "\nclass Huge {}\n");
        var site = Site();
        var status = await site.GetRequiredService<CodeCompilation>().CompileAsync("test", default);
        Assert.True(status.Succeeded);
        var skipped = Assert.Single(status.Diagnostics, d => d.Id == "AB0100");
        Assert.Equal(("Huge.cs", CodeDiagnostic.Warning), (skipped.File, skipped.Severity));
        using (var scope = site.CreateScope())
            Assert.Equal(["orders.bookings", "orders.rules", "site.rules"], scope.ServiceProvider.GetRequiredService<DataSourceHandlers>().All.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_cancelled_compile_does_not_hide_the_folder_from_the_next_one()
    {
        await Write("Rules.cs", "namespace Site.Code;\npublic sealed class Rules : AurorisNet.AppBlocks.DataSources.IDataSourceHandler { public string Alias => \"orders.rules\"; }\n");
        var site = Site();
        using var request = new CancellationTokenSource();
        var compiler = new InterruptedOnce(request);
        using var compilation = new CodeCompilation(new CodeFolder(root), compiler,
            site.GetRequiredService<IServiceScopeFactory>(), site.GetRequiredService<ILogger<CodeCompilation>>());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => compilation.CompileAsync("save", request.Token));
        Assert.Equal(1, compiler.Calls);
        Assert.Equal(0, compilation.Serving.Number);

        // The folder has not changed since, and it is compiled all the same: an attempt that did not finish is no attempt.
        var next = await compilation.CompileAsync("file change", default);
        Assert.True(next.Succeeded);
        Assert.Equal(1, next.Generation);
        Assert.Equal(2, compiler.Calls);
    }

    /// <summary>The real compiler, whose first compile is running when its request goes away.</summary>
    private sealed class InterruptedOnce(CancellationTokenSource request) : ICodeCompiler
    {
        private readonly RoslynCompiler compiler = new();
        public int Calls { get; private set; }

        public RoslynOutput Compile(string assemblyName, IReadOnlyList<(string Path, string Text)> sources, Func<string, string> relative, CancellationToken ct)
        {
            if (++Calls == 1)
            {
                request.Cancel();
                ct.ThrowIfCancellationRequested();
            }
            return compiler.Compile(assemblyName, sources, relative, ct);
        }
    }

    [Fact]
    public async Task Without_a_compiler_the_folder_is_never_compiled_or_created()
    {
        var site = Site(compiler: false);
        var compilation = site.GetRequiredService<CodeCompilation>();
        await compilation.StartAsync(default);
        Assert.False(compilation.CanCompile);
        Assert.False(Directory.Exists(root));

        await Write("Rules.cs", "namespace Site.Code;\npublic sealed class Rules : AurorisNet.AppBlocks.DataSources.IDataSourceHandler { public string Alias => \"orders.rules\"; }\n");
        var status = await compilation.CompileAsync("test", default);
        Assert.False(status.CanCompile);
        Assert.Null(status.Attempted);
        Assert.Equal(0, compilation.Serving.Number);
        using var scope = site.CreateScope();
        Assert.Null(scope.ServiceProvider.GetRequiredService<DataSourceHandlers>().Find("orders.rules"));
        Assert.Single(compilation.Folder.Files());
    }

    [Fact]
    public async Task Startup_compiles_an_existing_folder_and_the_watcher_picks_up_changes()
    {
        await Write("Rules.cs", "namespace Site.Code;\npublic sealed class Rules : AurorisNet.AppBlocks.DataSources.IDataSourceHandler { public string Alias => \"orders.rules\"; }\n");
        var site = Site();
        var compilation = site.GetRequiredService<CodeCompilation>();
        await compilation.StartAsync(default);
        // The first reader waits for the startup compilation rather than seeing an empty folder.
        Assert.Equal(1, compilation.Serving.Number);

        await Write("Rules.cs", "namespace Site.Code;\npublic sealed class Rules : AurorisNet.AppBlocks.DataSources.IDataSourceHandler { public string Alias => \"orders.changed\"; }\n");
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (compilation.Status.Generation < 2 && DateTime.UtcNow < deadline) await Task.Delay(100);
        Assert.Equal(2, compilation.Status.Generation);
        Assert.Contains(compilation.Status.Classes, c => c.Alias == "orders.changed");
        await compilation.StopAsync(default);
    }

    [Fact]
    public async Task A_compiled_class_asking_for_its_own_registry_neither_hangs_startup_nor_recurses()
    {
        await Write("Rules.cs", """
            namespace Site.Code;
            public sealed class Rules : AurorisNet.AppBlocks.DataSources.IDataSourceHandler
            {
                public Rules(AurorisNet.AppBlocks.Code.CodeCompilation compilation, AurorisNet.AppBlocks.DataSources.DataSourceHandlers handlers)
                {
                    compilation.CompileAsync("constructor", default).GetAwaiter().GetResult();
                    _ = handlers.All.Count;
                }
                public string Alias => "orders.rules";
            }
            """);
        var site = Site();
        var compilation = site.GetRequiredService<CodeCompilation>();
        await compilation.StartAsync(default);
        var serving = Task.Run(() => compilation.Serving.Number);
        Assert.Same(serving, await Task.WhenAny(serving, Task.Delay(TimeSpan.FromSeconds(60))));
        Assert.Equal(1, await serving);
        Assert.True(compilation.Status.Succeeded);
        using var scope = site.CreateScope();
        var lookup = Task.Run(() => scope.ServiceProvider.GetRequiredService<DataSourceHandlers>().Find("orders.rules"));
        Assert.Same(lookup, await Task.WhenAny(lookup, Task.Delay(TimeSpan.FromSeconds(30))));
        Assert.Equal("orders.rules", (await lookup)?.Alias);
        await compilation.StopAsync(default);
    }

    private sealed class SiteOrders : IFormResource
    {
        public string Alias => "site.orders";
        public string ContractVersion => "1";
        public IReadOnlyList<FormField> Fields => [];
        public Task<FormResult> InitializeAsync(FormExecutionContext context, CancellationToken ct) => Task.FromResult(FormResult.Denied());
        public Task<FormResult> LoadAsync(string key, FormExecutionContext context, CancellationToken ct) => Task.FromResult(FormResult.Denied());
        public Task<FormResult> CreateAsync(JsonElement input, FormExecutionContext context, CancellationToken ct) => Task.FromResult(FormResult.Denied());
        public Task<FormResult> UpdateAsync(string key, JsonElement input, string? checksum, FormExecutionContext context, CancellationToken ct) => Task.FromResult(FormResult.Denied());
        public Task<FormResult> DeleteAsync(string key, string? checksum, FormExecutionContext context, CancellationToken ct) => Task.FromResult(FormResult.Denied());
    }

    private sealed class SiteRules : IDataSourceHandler { public string Alias => "site.rules"; }

    private sealed class SiteProvider : IBindVariableProvider
    {
        public ValueTask<IReadOnlyDictionary<string, object?>?> ResolveAsync(FormExecutionContext context, CancellationToken ct)
            => ValueTask.FromResult<IReadOnlyDictionary<string, object?>?>(new Dictionary<string, object?> { ["shared"] = "site" });
    }
}
