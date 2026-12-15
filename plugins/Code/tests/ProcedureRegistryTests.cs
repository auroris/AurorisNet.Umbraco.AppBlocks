using System.Text.Json;
using AurorisNet.AppBlocks.Api;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Procedures;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Hosting;

namespace AurorisNet.AppBlocks.Tests;

public sealed class ProcedureRegistryTests
{
    private static readonly ProcedureDefinition Example = new()
    {
        Name = "Lookup", Location = ProcedureLocation.CSharp, CodePath = "Shared/Lookup.cs",
        Method = ProcedureMethod.Get, Route = "lookup/:id", Callers = ProcedureCallers.Anonymous,
        Parameters = [new("id", ParameterSource.Query, "Int32", ProcedureDirection.In, true, false),
            new("abMemberGroups", ParameterSource.Query, "String", ProcedureDirection.In, false, false)],
    };

    [Fact]
    public async Task External_changes_conflict_and_invalid_entries_never_get_overwritten()
    {
        var directory = SiteDiagnostics.CreateTempSubdirectory("procedures-");
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["AppBlocks:DataRoot"] = directory.FullName;
        var store = new ProcedureStore(builder.Configuration, builder.Environment);
        var ct = TestContext.Current.CancellationToken;
        var empty = store.Read();
        var saved = await store.SaveAsync(empty, [Example], ct);
        Assert.NotEqual(empty.Revision, saved.Revision);
        Assert.True(store.OwnsPath("Shared"));
        Assert.False(store.OwnsPath("Shared2"));
        Assert.Equal("Lookup", saved.Find("lookup")?.Name);
        await Assert.ThrowsAsync<ProcedureConflictException>(() => store.SaveAsync(empty, [], ct));
        var path = Path.Combine(directory.FullName, "App_Data", "AppBlocks", "procedures.json");
        var original = await File.ReadAllTextAsync(path, ct);
        await File.WriteAllTextAsync(path, "{", ct);
        var fallback = store.Read();
        Assert.Single(fallback.Problems);
        Assert.Single(fallback.Entries);
        Assert.Throws<ProcedureConflictException>(() => store.Check(saved.Revision));
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { procedures = new object[] { Example,
            Example with { Name = "lookup" }, Example with { Name = "Independent" }, new { name = "NoLocation" } } }, ProcedureStore.Json), ct);
        var edited = store.Read();
        Assert.Equal("Independent", Assert.Single(edited.Entries).Name);
        Assert.Equal(2, edited.Problems.Count);
        await Assert.ThrowsAsync<ProcedureConflictException>(() => store.SaveAsync(edited, [], ct));
        await File.WriteAllTextAsync(path, original + " ", ct);
        Assert.Throws<ProcedureConflictException>(() => store.Check(saved.Revision));
        Assert.Empty(store.Read().Problems);
    }

    [Fact]
    public void Routes_and_reserved_parameters_are_checked_against_the_saved_signature()
    {
        var validator = new ProcedureValidator(Options.Create(new ApiEndpointOptions()));
        var valid = validator.Validate(Example);
        Assert.Equal(ParameterSource.Path, valid.Parameters[0].Source);
        Assert.Equal(ParameterSource.Context, valid.Parameters[1].Source);
        Assert.Throws<InvalidOperationException>(() => validator.Validate(Example with { Name = "class" }));
        Assert.Throws<InvalidOperationException>(() => validator.Validate(Example with { Route = "orders/:other" }));
        Assert.Throws<InvalidOperationException>(() => validator.Validate(Example with { Route = "orders/:abMemberGroups" }));
        Assert.Throws<InvalidOperationException>(() => validator.Validate(Example with { Method = ProcedureMethod.Post }));
        Assert.Throws<InvalidOperationException>(() => validator.Validate(Example with { Callers = null }));
        Assert.Throws<InvalidOperationException>(() => validator.Validate(Example with { Callers = ProcedureCallers.MemberGroups }));
        Assert.Equal(ParameterSource.DataSource, validator.Validate(Example with { Method = null, Route = null, Callers = null }).Parameters[0].Source);
    }

    [Fact]
    public void Only_member_group_names_are_supplied_and_the_csv_uses_ordinal_order()
    {
        var user = new DataSourceUser("member", null, null, null, ["z", "A,B", "B\"C", "E\nF"], false);
        Assert.Equal("\"A,B\",\"B\"\"C\",\"E\nF\",z", ProcedureContext.GroupList(user));
        Assert.Empty(ProcedureContext.GroupList(user with { IsBackOfficeUser = true }));
        Assert.Empty(ProcedureContext.GroupList(DataSourceUser.Anonymous));
    }
}
