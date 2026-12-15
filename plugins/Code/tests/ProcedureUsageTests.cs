using AurorisNet.AppBlocks.Procedures;

namespace AurorisNet.AppBlocks.Tests;

public sealed class ProcedureUsageTests
{
    [Theory]
    [InlineData("  PROCEDURE OrderList(id => :REPORT.id)", false, "  PROCEDURE NewList(id => :REPORT.id)")]
    [InlineData("PROCEDURE OrderListOther(id => 1)", false, null)]
    [InlineData("SELECT 'PROCEDURE OrderList' FROM orders", false, null)]
    [InlineData("-- insert\nPROCEDURE OrderList(id => 1)\n-- update\nPROCEDURE Other(id => 'OrderList')", true,
        "-- insert\nPROCEDURE NewList(id => 1)\n-- update\nPROCEDURE Other(id => 'OrderList')")]
    [InlineData("-- insert\nSELECT 'OrderList'\n-- delete\nPROCEDURE orderlist(id => :FIELD.id)", true,
        "-- insert\nSELECT 'OrderList'\n-- delete\nPROCEDURE NewList(id => :FIELD.id)")]
    public void Rewrite_changes_only_a_parsed_call_name(string input, bool sections, string? expected)
        => Assert.Equal(expected, ProcedureUsageService.RewriteText(input, sections, "OrderList", "NewList"));
}
