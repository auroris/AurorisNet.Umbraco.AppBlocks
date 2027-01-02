using System.Text.Json;
using AurorisNet.AppBlocks.DataSources;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>The comparisons that decide whether a row changed under an editor and whether a submitted value is a change at all.</summary>
public sealed class FieldValuesTests
{
    [Fact]
    public void A_checksum_tells_no_value_from_empty_text_and_keeps_each_value_with_its_column()
    {
        static string Sum(params (string Column, object? Value)[] row) => FieldValues.Checksum(row);
        Assert.Equal(Sum(("A", "b"), ("B", 1.50m)), Sum(("A", "b"), ("B", 1.50m)));
        Assert.Equal(32, Sum(("A", "b")).Length);
        // A column set to empty text from NULL, or the reverse, is a change another editor must hear about.
        Assert.NotEqual(Sum(("A", null)), Sum(("A", "")));
        Assert.NotEqual(Sum(("A", null), ("B", "c")), Sum(("A", "c"), ("B", null)));
        // Text that moved from one column to its neighbour, in part or whole, is another row.
        Assert.NotEqual(Sum(("A", "b"), ("B", "c")), Sum(("A", "bc"), ("B", "")));
        Assert.NotEqual(Sum(("A", "b"), ("B", "c")), Sum(("A", "c"), ("B", "b")));
        Assert.NotEqual(Sum(("A", "b")), Sum(("B", "b")));
        Assert.NotEqual(Sum(("A", true)), Sum(("A", false)));
    }

    [Theory]
    [InlineData(0.1, "0.1")]
    [InlineData(-1234.56, "-1234.56")]
    [InlineData(1e16, "10000000000000000")]
    [InlineData(0.1 + 0.2, "0.3")]
    public void A_floating_point_column_reads_as_the_number_that_was_written(double stored, string expected)
        => Assert.Equal(expected, FieldValues.ToJson(FieldValues.FromDatabase(stored, FieldKinds.Number)));

    [Fact]
    public void Only_the_stored_value_sent_back_as_it_was_loaded_is_no_change()
    {
        static JsonElement Sent(string json) => JsonDocument.Parse(json).RootElement;
        Assert.True(FieldValues.Unchanged(Sent("null"), null));
        Assert.True(FieldValues.Unchanged(Sent("\"\""), ""));
        Assert.False(FieldValues.Unchanged(Sent("\"\""), null));
        Assert.False(FieldValues.Unchanged(Sent("null"), ""));
        Assert.True(FieldValues.Unchanged(Sent("\"Paint\""), "Paint"));
        Assert.False(FieldValues.Unchanged(Sent("\"paint\""), "Paint"));
        // Numbers, dates and times travel as text: the stored value's own text is no change, and another spelling of it is checked like any new value.
        Assert.True(FieldValues.Unchanged(Sent("\"12.50\""), 12.50m));
        Assert.False(FieldValues.Unchanged(Sent("\"12.5\""), 12.50m));
        Assert.False(FieldValues.Unchanged(Sent("12.50"), 12.50m));
        Assert.True(FieldValues.Unchanged(Sent("\"2026-05-01\""), new DateOnly(2026, 5, 1)));
        Assert.False(FieldValues.Unchanged(Sent("\"2026-05-02\""), new DateOnly(2026, 5, 1)));
        Assert.True(FieldValues.Unchanged(Sent("true"), true));
        Assert.False(FieldValues.Unchanged(Sent("false"), true));
        Assert.False(FieldValues.Unchanged(Sent("\"true\""), true));
    }
}
