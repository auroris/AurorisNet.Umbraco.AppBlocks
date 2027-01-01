using System.Text.Json;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.SqlWorkspace;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>What the builder needs of each database: its catalog, and that it takes what the builder writes.</summary>
internal static class SqlBuilderChecks
{
    public static async Task CheckAsync(SqlBench bench)
    {
        await StatementsAsync(bench);
        await CatalogAsync(bench);
    }

    /// <summary>Runs every statement of builder-statements.json for this database, over tables with the columns they use.</summary>
    private static async Task StatementsAsync(SqlBench bench)
    {
        string[] tables = ["AB_STAFF (STAFF_ID int, NAME varchar(50), MANAGER_ID int)", "AB_CUSTOMERS (CUSTOMER_ID int, NAME varchar(50), REGION varchar(50), REP_ID int)",
            "AB_ORDERS (ORDER_ID int, CUSTOMER_ID int, STATUS varchar(50), TAKEN_BY int)", "AB_LINES (ORDER_ID int, LINE_NO int, QUANTITY int, {KEY} int)"];
        var key = bench.Kind switch { DatabaseDialect.SqlServer => "[KEY]", DatabaseDialect.Postgres => "\"key\"", _ => "\"KEY\"" };
        using var file = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "builder-statements.json"), TestContext.Current.CancellationToken));
        try
        {
            foreach (var table in tables) Assert.Null((await bench.RunAsync("CREATE TABLE " + table.Replace("{KEY}", key))).Outcomes[0].Error);
            foreach (var statement in file.RootElement.GetProperty(await DialectAsync(bench)).EnumerateArray().Select(item => item.GetString()!))
            {
                var result = await bench.RunAsync(statement, rows: 1);
                Assert.True(result.Error is null && Assert.Single(result.Outcomes).Error is null, statement + "\n" + (result.Error ?? result.Outcomes[0].Error));
            }
            foreach (var script in file.RootElement.GetProperty("saved").GetProperty(await DialectAsync(bench)).EnumerateArray().Select(item => item.GetString()!))
            {
                var result = await bench.RunAsync(script);
                var error = result.Error ?? result.Outcomes.FirstOrDefault(outcome => outcome.Error is not null)?.Error;
                Assert.True(error is null, script + "\n" + error);
            }
        }
        finally { foreach (var table in tables) await bench.RunAsync("DROP TABLE " + table.Split(' ')[0]); }
    }

    private static async Task<string> DialectAsync(SqlBench bench) => (await bench.Catalog.ReadAsync("Test", TestContext.Current.CancellationToken)).Dialect;

    private static async Task CatalogAsync(SqlBench bench)
    {
        var kind = bench.Kind;
        var oracle = kind is DatabaseDialect.Oracle or DatabaseDialect.Oracle11g;
        string[] tables = ["ab_staff", "ab_boxes", "ab_labels", "Ab Odd", "ab_view"];
        string Quoted(string name) => kind == DatabaseDialect.SqlServer ? "[" + name + "]" : "\"" + name + "\"";
        string Made(string name) => name == "Ab Odd" ? Quoted(name) : name;
        // As the database keeps a name that was written without quotes.
        string Kept(string name) => oracle && name != "Ab Odd" ? name.ToUpperInvariant() : name;
        var other = kind switch { DatabaseDialect.SqlServer => "dbo2", DatabaseDialect.Postgres => "ab2_" + Guid.NewGuid().ToString("N"), _ => null };
        async Task Do(string sql)
        {
            var result = await bench.RunAsync(sql);
            Assert.Null(result.Error);
            Assert.All(result.Outcomes, outcome => Assert.Null(outcome.Error));
        }
        try
        {
            await Do("CREATE TABLE ab_staff (staff_id int NOT NULL PRIMARY KEY, name varchar(80) NOT NULL, manager_id int REFERENCES ab_staff (staff_id), rate decimal(10, 2))");
            await Do("CREATE TABLE ab_boxes (line int NOT NULL, box int NOT NULL, packed_by int, checked_by int, PRIMARY KEY (box, line), FOREIGN KEY (packed_by) REFERENCES ab_staff (staff_id), FOREIGN KEY (checked_by) REFERENCES ab_staff (staff_id))");
            await Do("CREATE TABLE ab_labels (b int, l int, FOREIGN KEY (b, l) REFERENCES ab_boxes (box, line))");
            await Do($"CREATE TABLE {Quoted("Ab Odd")} ({Quoted("Key")} int, {Quoted("a\u00e9 b")} varchar(20))");
            await Do("CREATE VIEW ab_view AS SELECT name FROM ab_staff");
            if (other is not null)
            {
                await Do($"CREATE SCHEMA {other}");
                await Do($"CREATE TABLE {other}.ab_staff (x int)");
                await Do($"CREATE TABLE {other}.ab_far (x int REFERENCES {(kind == DatabaseDialect.SqlServer ? "dbo." : "")}ab_staff (staff_id))");
            }

            var catalog = await bench.Catalog.ReadAsync("Test", TestContext.Current.CancellationToken);
            Assert.Equal(kind switch { DatabaseDialect.Sqlite => "sqlite", DatabaseDialect.SqlServer => "sqlserver", DatabaseDialect.Postgres => "postgres", _ => "oracle" }, catalog.Dialect);
            var home = catalog.Tables.Single(table => table.Name == Kept("ab_view"));
            Assert.True(home.Bare);
            Assert.Empty(home.Key);
            CatalogTable Table(string name) => catalog.Tables.Single(table => table.Name == Kept(name) && table.Schema == home.Schema);
            Assert.All(tables, name => Assert.True(Table(name).Bare));
            Assert.Equal([Kept("staff_id")], Table("ab_staff").Key);
            Assert.Equal([Kept("box"), Kept("line")], Table("ab_boxes").Key);
            Assert.Empty(Table("Ab Odd").Key);
            Assert.Equal(new[] { "ab_boxes(checked_by) ab_staff(staff_id)", "ab_boxes(packed_by) ab_staff(staff_id)", "ab_labels(b,l) ab_boxes(box,line)", "ab_staff(manager_id) ab_staff(staff_id)" },
                catalog.Links.Where(link => link.Schema == home.Schema && link.Table.StartsWith("ab_", StringComparison.OrdinalIgnoreCase))
                    .Select(link => $"{link.Table}({string.Join(',', link.Columns)}) {link.ToTable}({string.Join(',', link.ToColumns)})".ToLowerInvariant()).Order(StringComparer.Ordinal));
            if (other is not null)
            {
                Assert.False(catalog.Tables.Single(table => table.Name == "ab_staff" && table.Schema == other).Bare);
                var far = catalog.Links.Single(link => link.Table == "ab_far");
                Assert.Equal((other, home.Schema), (far.Schema, far.ToSchema));
            }

            var read = await bench.Catalog.ColumnsAsync("Test", ["AB_STAFF", Quoted("Ab Odd"), "ab_missing", "not a name", other is null ? "ab_view" : other + ".ab_staff"], TestContext.Current.CancellationToken);
            Assert.Equal((Kept("ab_staff"), home.Schema), (read[0]!.Name, read[0]!.Schema));
            Assert.Equal(new[] { "staff_id", "name", "manager_id", "rate" }.Select(Kept), read[0]!.Columns.Select(column => column.Name));
            Assert.Contains("80", read[0]!.Columns[1].Type);
            Assert.EndsWith("(10,2)", read[0]!.Columns[3].Type.Replace(" ", ""));
            Assert.Equal(["Key", "a\u00e9 b"], read[1]!.Columns.Select(column => column.Name));
            Assert.Null(read[2]);
            Assert.Null(read[3]);
            Assert.Equal(other is null ? Kept("name") : "x", Assert.Single(read[4]!.Columns).Name);
        }
        finally
        {
            if (oracle) foreach (var name in tables.Reverse()) await bench.RunAsync(name == "ab_view" ? "DROP VIEW ab_view" : $"DROP TABLE {Made(name)} CASCADE CONSTRAINTS PURGE");
            if (other is not null && kind == DatabaseDialect.Postgres) await bench.RunAsync($"DROP SCHEMA {other} CASCADE");
        }
    }
}
