using AurorisNet.AppBlocks.Connections;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>Runs the existing SQL Server integration scenarios against an opt-in, disposable database.</summary>
public sealed class SqlServerLiveTests(ITestOutputHelper output) : SqlServerLiveFixture(output)
{
    [Fact(Explicit = true)]
    public Task Forms_support_generated_keys_triggers_concurrency_and_row_restrictions()
        => Run(SqlServerDataSourceTests.ExerciseEngine,
            ("TRIGGER", "ORDERS_AUDIT"), ("TABLE", "NOTES"), ("TABLE", "ORDERS"), ("TABLE", "ORDER_AUDIT"));

    [Fact(Explicit = true)]
    public Task Application_schema_runs_go_batches_and_is_idempotent()
        => Run(ApplicationDatabaseTests.ExerciseSqlServerSchema,
            ("VIEW", "ITEM_NAMES"), ("TABLE", "ITEMS"), ("TABLE", "APP_SCHEMA"));

}
