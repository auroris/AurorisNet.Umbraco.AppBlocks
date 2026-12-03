using AurorisNet.AppBlocks.DataSources;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.Forms.Authoring;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Forms;

namespace AurorisNet.AppBlocks.Tests;

public sealed class PackageTests
{
    [Fact]
    public async Task Typed_registrations_forward_one_instance_per_scope_and_validate_the_forms()
    {
        var services = new ServiceCollection().AddFormResource<SampleOrdersResource>().AddFormResource<SampleOrdersResource>();
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();
        var form = first.ServiceProvider.GetRequiredService<SampleOrdersResource>();
        Assert.Same(form, Assert.Single(first.ServiceProvider.GetServices<IFormResource>()));
        Assert.NotSame(form, second.ServiceProvider.GetRequiredService<IFormResource>());
        await new FormResourceValidation(provider.GetRequiredService<IServiceScopeFactory>()).StartAsync(default);

        services.AddScoped<IFormResource, SampleOrdersResource>();
        using var duplicates = services.BuildServiceProvider(validateScopes: true);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new FormResourceValidation(duplicates.GetRequiredService<IServiceScopeFactory>()).StartAsync(default));
        Assert.Contains(SampleOrdersResource.ResourceAlias, error.Message);
        Assert.Contains(typeof(SampleOrdersResource).FullName!, error.Message);
    }

    [Fact]
    public void Discovery_keeps_multiple_forms_and_their_nested_fields_separate()
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid(); var a = Guid.NewGuid(); var b = Guid.NewGuid();
        object Block(Guid key, string alias, string field = "") => new
        {
            key, contentTypeKey = BlockDefinitionKeys.Key(alias), values = new[] { new { alias = "field", value = field } },
        };
        object Layout(Guid form, Guid field) => new { contentKey = form, areas = new[] { new { alias = "fields", items = new[] { new { contentKey = field, areas = Array.Empty<object>() } } } } };
        var json = JsonSerializer.Serialize(new
        {
            contentData = new[] { Block(first, "appForm"), Block(a, "appText", "title"), Block(second, "appForm"), Block(b, "appNumber", "amount") },
            layout = new Dictionary<string, object> { ["Umbraco.BlockGrid"] = new[] { Layout(first, a), Layout(second, b) } },
        });
        var forms = FormInventory.Parse(Guid.NewGuid(), "Draft page", false, "fr", json);
        Assert.Equal(2, forms.Count);
        Assert.Equal("title", Assert.Single(forms[0].Fields).Key);
        Assert.Equal("amount", Assert.Single(forms[1].Fields).Key);
        Assert.All(forms, f => { Assert.False(f.Published); Assert.Equal("fr", f.Culture); });
    }

    [Fact]
    public async Task Generated_sample_compiles_and_round_trips_values_with_auth_and_concurrency()
    {
        var form = new DiscoveredForm(Guid.NewGuid(), Guid.NewGuid(), null, "Example", "Example", "", false,
            [new("title\"with-characters", "Title", "text", Required: true, MaxLength: 100), new("amount", "Amount", "number"), new("done", "Done", "checkbox"),
                new("select", "SQL keyword", "text"), new("equals", "Record member", "text"), new("title-with-characters", "Duplicate identifier", "text"), new("id", "Identifier", "text")]);
        var source = FormSampleGenerator.Generate(form);
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Append(typeof(SqliteConnection).Assembly.Location).Distinct().Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("GeneratedSample" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText("global using System; global using System.Threading; global using System.Threading.Tasks;\n" + source)],
            references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var stream = new MemoryStream();
        var emit = compilation.Emit(stream);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        var assembly = Assembly.Load(stream.ToArray());
        var type = assembly.GetType("AurorisNet.AppBlocks.Forms.Generated.SampleFormRepository")!;
        var valuesType = assembly.GetType("AurorisNet.AppBlocks.Forms.Generated.SampleFormValues")!;
        var recordType = assembly.GetType("AurorisNet.AppBlocks.Forms.Generated.SampleFormRecord")!;
        var root = SiteDiagnostics.CreateTempSubdirectory("appblocks-sample-").FullName;
        var connectionString = "Data Source=" + Path.Combine(root, "sample.db");
        await using (var connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = (string)type.GetField("ExampleSchema")!.GetRawConstantValue()!;
            await command.ExecuteNonQueryAsync();
        }
        var repository = Activator.CreateInstance(type, connectionString, (Func<ClaimsPrincipal, bool>)(_ => true))!;
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "member-1")], "test"));
        var values = Activator.CreateInstance(valuesType)!;
        valuesType.GetProperty("TitleWithCharacters")!.SetValue(values, "O'Brien; DROP TABLE SampleForm; --");
        valuesType.GetProperty("Amount")!.SetValue(values, 123.45m);
        valuesType.GetProperty("Done")!.SetValue(values, true);
        async Task<bool> Save(string? checksum) => await (Task<bool>)type.GetMethod("SaveAsync")!.Invoke(repository, ["record-1", checksum, values, principal, CancellationToken.None])!;
        async Task<object> Read()
        {
            var read = (Task)type.GetMethod("ReadAsync")!.Invoke(repository, ["record-1", principal, CancellationToken.None])!;
            await read;
            return read.GetType().GetProperty("Result")!.GetValue(read)!;
        }
        string Checksum(object record) => (string)recordType.GetProperty("Checksum")!.GetValue(record)!;
        Assert.True(await Save(null));
        Assert.False(await Save(null));
        var record = await Read();
        var actualValues = recordType.GetProperty("Values")!.GetValue(record);
        Assert.Equal("O'Brien; DROP TABLE SampleForm; --", valuesType.GetProperty("TitleWithCharacters")!.GetValue(actualValues));
        Assert.DoesNotContain("Version", (string)type.GetField("ExampleSchema")!.GetRawConstantValue()!);
        // The checksum read with the record saves once; after that save changed the row, it is stale.
        var first = Checksum(record);
        Assert.Equal(first, Checksum(await Read()));
        valuesType.GetProperty("Amount")!.SetValue(values, 99m);
        Assert.True(await Save(first));
        Assert.False(await Save(first));
        var second = Checksum(await Read());
        Assert.NotEqual(first, second);
        Assert.True(await Save(second));
        var denied = (Task)type.GetMethod("ReadAsync")!.Invoke(repository, ["record-1", new ClaimsPrincipal(), CancellationToken.None])!;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => denied);
    }
}
