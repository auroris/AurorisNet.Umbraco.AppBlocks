using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;

namespace AurorisNet.AppBlocks.Tests;

public sealed class DataSourcePublishValidatorTests
{
    [Fact]
    public void A_definition_names_the_application_values_its_SQL_and_defaults_use()
    {
        var errors = new List<string>();
        var values = new Dictionary<string, object?> {
            ["alias"] = "activities", ["access"] = "Public", ["connection"] = "Db", ["keyColumns"] = "ID",
            ["source"] = "SELECT ID, TENANT FROM ACTIVITIES WHERE TENANT = :APP.tenant -- :APP.comment is text",
            ["rowRestriction"] = "REGION = :APP.region OR :APP.TENANT IS NULL",
            ["insertDefaults"] = "PERIOD = :APP.period\nTENANT = :APP.tenant",
            ["customStatements"] = "-- delete\nDELETE FROM ACTIVITIES WHERE ID = :FIELD.id AND OWNER = :APP.owner",
        };
        var definition = DataSourceDefinition.Read(Guid.NewGuid(), "Activities", alias => values.GetValueOrDefault(alias), picked => [], errors);
        Assert.True(definition is not null, string.Join(" ", errors));
        Assert.Equal(["tenant", "region", "owner", "period"], definition.ApplicationNames());

        // Publishing warns, and does not refuse, when declared names leave one unanswered.
        var validator = new DataSourcePublishValidator(null!, null!, null!, [], providers: new BindVariableProviders([new Declaring("tenant", "region", "period")]));
        Assert.Contains(":APP.owner is not declared", validator.Warning(Guid.NewGuid(), "Activities", alias => values.GetValueOrDefault(alias)));
        var silent = new DataSourcePublishValidator(null!, null!, null!, [], providers: new BindVariableProviders([new Provider(null)]));
        Assert.Null(silent.Warning(Guid.NewGuid(), "Activities", alias => values.GetValueOrDefault(alias)));
    }

    private sealed class Provider(IReadOnlyDictionary<string, object?>? values) : IBindVariableProvider
    {
        public int Calls { get; private set; }
        public ValueTask<IReadOnlyDictionary<string, object?>?> ResolveAsync(FormExecutionContext context, CancellationToken ct) { Calls++; return ValueTask.FromResult(values); }
    }

    private sealed class Declaring(params string[] names) : IBindVariableProvider
    {
        public IReadOnlyCollection<string> Names => names;
        public ValueTask<IReadOnlyDictionary<string, object?>?> ResolveAsync(FormExecutionContext context, CancellationToken ct)
            => ValueTask.FromResult<IReadOnlyDictionary<string, object?>?>(names.ToDictionary(name => name, name => (object?)name));
    }
}
