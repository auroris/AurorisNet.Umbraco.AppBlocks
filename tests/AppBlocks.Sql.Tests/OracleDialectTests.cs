using System.Data.Common;
using AurorisNet.AppBlocks.Connections;
using Oracle.ManagedDataAccess.Client;
using AurorisNet.AppBlocks.DataSources;

namespace AurorisNet.AppBlocks.Tests;

public sealed class OracleDialectTests
{
    [Theory]
    [InlineData(DatabaseDialect.Oracle)]
    [InlineData(DatabaseDialect.Oracle11g)]
    public void Oracle_commands_bind_by_name_and_compile_without_values(DatabaseDialect kind)
    {
        using var command = new OracleCommand();
        var dialect = SqlDialect.For(kind)!;
        dialect.ConfigureCommand(command);
        Assert.True(command.BindByName);
        command.Parameters.Add(new OracleParameter("id", 1));
        dialect.ConfigureCompilation(command);
        Assert.Empty(command.Parameters.Cast<DbParameter>());
        Assert.Equal("EXPLAIN PLAN FOR SELECT :id FROM DUAL", dialect.CompileOnly("SELECT :id FROM DUAL"));
    }
}
