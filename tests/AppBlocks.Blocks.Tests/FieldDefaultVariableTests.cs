using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using AurorisNet.AppBlocks.Blocks;

namespace AurorisNet.AppBlocks.Tests;

public sealed class FieldDefaultVariableTests
{
    [Fact]
    public void Field_defaults_read_the_application_values_and_resolve_to_nothing_without_them()
    {
        var query = new QueryCollection(new Dictionary<string, StringValues> { ["topic"] = "sales" });
        var application = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["tenant"] = "acme", ["since"] = new DateOnly(2026, 11, 1) };
        var variables = new AppBindVariables("1", null, "pilot", null, DateTimeOffset.Now, query, application);
        Assert.Equal("acme", variables.Resolve(":APP.tenant", "text"));
        Assert.Equal("acme", variables.Resolve(":app.TENANT", "text"));
        Assert.Equal("2026-11-01", variables.Resolve(":APP.since", "date"));
        Assert.Null(variables.Resolve(":APP.region", "text"));
        Assert.Equal("sales", variables.Resolve(":PARAM.topic", "text"));
        // Without providers, as in a paper report rendered on its own, the application variables leave the field as the resource set it.
        var nowhere = new AppBindVariables("1", null, "pilot", null, DateTimeOffset.Now, query);
        Assert.Null(nowhere.Resolve(":APP.tenant", "text"));
        Assert.Equal("sales", nowhere.Resolve(":PARAM.topic", "text"));
    }

    [Fact]
    public void A_parameter_the_address_repeats_has_no_value_for_a_field_default_as_for_a_data_source()
    {
        var query = new QueryCollection(new Dictionary<string, StringValues> {
            ["id"] = new(["1", "2"]), ["same"] = new(["7", "7"]), ["topic"] = "sales", ["blank"] = "",
        });
        var variables = new AppBindVariables("1", null, "pilot", null, DateTimeOffset.Now, query);
        // Neither the first nor the last of ?id=1&id=2 is the value, and two that agree are still two.
        Assert.Null(variables.Resolve(":PARAM.id", "text"));
        Assert.Null(variables.Resolve(":param.ID", "number"));
        Assert.Null(variables.Resolve(":PARAM.same", "text"));
        Assert.Equal("sales", variables.Resolve(":PARAM.topic", "text"));
        Assert.Null(variables.Resolve(":PARAM.blank", "text"));
        Assert.Null(variables.Resolve(":PARAM.missing", "text"));

        // The data sources' reading of the same address agrees name by name.
        var bound = AurorisNet.AppBlocks.Forms.FormRequestValues.Parameters(query);
        Assert.Equal(["blank", "topic"], bound.Keys.Order());
        foreach (var name in new[] { "id", "same", "topic", "missing" })
            Assert.Equal(bound.GetValueOrDefault(name), variables.Resolve(":PARAM." + name, "text"));
    }

    [Fact]
    public void Field_defaults_read_the_clock_and_the_person_with_the_names_the_data_sources_use()
    {
        var query = new QueryCollection(new Dictionary<string, StringValues> { ["topic"] = "sales" });
        var variables = new AppBindVariables("1001", "S-1-5-21-1", "pilot", null, new DateTimeOffset(2026, 10, 23, 23, 30, 0, TimeSpan.FromHours(-6)), query);
        Assert.Equal(("1001", "S-1-5-21-1", "pilot", null), (variables.Resolve(":USER_KEY", "text"), variables.Resolve(":user_sid", "text"), variables.Resolve(" :USER_NAME ", "text"), variables.Resolve(":USER_EMAIL", "text")));
        Assert.Equal("2026-10-23T23:30:00-06:00", variables.Resolve(":NOW", "datetime"));
        Assert.Equal("2026-10-24", variables.Resolve(":NOW_UTC", "date"));
        Assert.Equal("2026-10-24T05:30:00Z", variables.Resolve(":NOW_UTC", "text"));
        // A date-time carries its offset, so :NOW_UTC gives a date-time field the UTC moment with +00:00.
        Assert.Equal("2026-10-24T05:30:00+00:00", variables.Resolve(":NOW_UTC", "datetime"));
        Assert.Null(variables.Resolve(":NOW", "number"));
        // What is not a variable a default can name stays the text it is.
        foreach (var text in new[] { ":USER_GROUPS", ":FIELD.topic", ":ARG.topic", ":NOT_A_VARIABLE", ":PARAM.", "plain text" })
            Assert.Equal(text, variables.Resolve(text, "text"));
    }
}
