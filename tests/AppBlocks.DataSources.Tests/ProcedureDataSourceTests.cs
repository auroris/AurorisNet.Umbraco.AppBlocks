using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Procedures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AurorisNet.AppBlocks.Tests;

public sealed partial class DataSourceTests
{
    [Theory]
    [InlineData("PROCEDURE ListTasks(x => :PARAM.x, label => 'Bob''s, task', n => -2, empty => NULL)", true)]
    [InlineData("PROCEDURE ListTasks", true)]
    [InlineData("PROCEDURE ListTasks(x => 1, X => 2)", false)]
    [InlineData("PROCEDURE ListTasks(x => :ARG.x)", false)]
    [InlineData("PROCEDURE ListTasks(x => :USER_GROUPS)", false)]
    [InlineData("PROCEDURE ListTasks(x => :FIELD.x)", false)]
    [InlineData("PROCEDURE ListTasks(x => 1); DELETE FROM TASKS", false)]
    [InlineData("PROCEDURE ListTasks(x => 1,)", false)]
    public void Procedure_calls_are_parsed_as_a_whole(string text, bool valid)
    {
        var errors = new List<string>();
        var call = ProcedureCallSpec.Parse(text, SqlUse.RowSource, errors);
        Assert.Equal(valid, call is not null && errors.Count == 0);
    }

    [Fact]
    public async Task Create_only_procedure_replays_without_a_second_write_and_rechecks_access()
    {
        var bridge = new TestProcedures();
        var procedureRuntime = new DataSourceRuntime(services.GetRequiredService<IApplicationConnectionFactory>(),
            services.GetRequiredService<ILogger<DataSourceRuntime>>(), new FixedTime(Now), procedures: bridge);
        var definition = new DataSourceDefinition {
            Key = Guid.NewGuid(), Name = "Log", Alias = "log", Connection = "TasksDb", Source = "",
            Access = DataSourceAccess.NotPublic, AllowInsert = true, CustomStatements = new(Insert: "PROCEDURE AddLog"),
        };
        var source = new SqlDataSource(definition, procedureRuntime, new TestUsers(), [], procedures: bridge);
        Assert.Null(source.Problem);
        Assert.Equal([("entry", FieldKinds.Text), ("amount", FieldKinds.Number)], source.Fields.Select(f => (f.Key, f.Kind)));
        var context = Context(Owner);
        var first = await source.CreateAsync(Json(new { entry = "Once" }), context, default);
        var retry = await source.CreateAsync(Json(new { entry = "Once" }), context, default);
        Assert.Equal(200, first.Status);
        Assert.Equal(200, retry.Status);
        Assert.Null(first.Record!.Key);
        Assert.Equal(1, bridge.Writes);
        Assert.Equal(422, (await source.CreateAsync(Json(new { entry = "Changed" }), context, default)).Status);
        bridge.Deny = true;
        Assert.Equal(403, (await source.CreateAsync(Json(new { entry = "Once" }), context, default)).Status);
        Assert.Equal(1, bridge.Writes);
        bridge.Revision = "changed";
        Assert.NotEqual(source.ContractVersion, new SqlDataSource(definition, procedureRuntime, new TestUsers(), [], procedures: bridge).ContractVersion);
    }

    private sealed class TestProcedures : IProcedureBridge, IProcedureInvoker
    {
        public string Revision { get; set; } = "first";
        public bool Deny { get; set; }
        public int Writes { get; private set; }
        public ProcedureDescription? Describe(string name) => name == "AddLog"
            ? new(name, Revision, null, true, false, [
                new("entry", "nvarchar(100)", true, false, true, false, false),
                new("amount", "decimal(18,2)", true, false, false, true, false),
                new("payload", "varbinary(max)", true, false, false, true, false)], []) : null;
        public string RenderFunction(string name, IReadOnlyList<ProcedureBoundArgument> arguments) => throw new NotSupportedException();
        public Task AuthorizeAsync(ProcedureInvocation invocation, CancellationToken cancellationToken = default)
            => Deny ? Task.FromException(new ProcedureAccessException("Denied")) : Task.CompletedTask;
        public async Task<ProcedureResult> InvokeAsync(ProcedureInvocation invocation, CancellationToken cancellationToken = default)
        {
            await AuthorizeAsync(invocation, cancellationToken);
            using var command = invocation.DbConnection!.CreateCommand();
            command.Transaction = invocation.Transaction;
            command.CommandText = "INSERT INTO TASK_LOG (ENTRY) VALUES (@entry)";
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@entry";
            parameter.Value = invocation.Arguments["entry"]!;
            command.Parameters.Add(parameter);
            await command.ExecuteNonQueryAsync(cancellationToken);
            Writes++;
            return new([], new Dictionary<string, object?>());
        }
    }

    [Theory]
    [InlineData("success", 200, 1, 2)]
    [InlineData("refusal", 422, 0, 0)]
    [InlineData("wrong scope", 403, 0, 0)]
    public async Task Table_master_and_procedure_details_share_a_transaction_and_verify_scope(string mode, int status, int masters, int details)
    {
        Execute("CREATE TABLE PROCEDURE_ROWS (ID INTEGER PRIMARY KEY, MASTER_ID INTEGER NOT NULL, TITLE TEXT NOT NULL)");
        var bridge = new DetailProcedures { Mode = mode };
        var procedureRuntime = new DataSourceRuntime(services.GetRequiredService<IApplicationConnectionFactory>(),
            services.GetRequiredService<ILogger<DataSourceRuntime>>(), new FixedTime(Now), procedures: bridge);
        var master = Working(Tasks(("concurrencyMode", DataSourceConcurrency.LastSaveWins)));
        var definition = new DataSourceDefinition {
            Key = Guid.NewGuid(), Name = "Details", Alias = "details", Connection = "TasksDb", Source = "PROCEDURE ListRows",
            KeyColumns = ["ID"], Access = DataSourceAccess.NotPublic, AllowInsert = true, CustomStatements = new(Insert: "PROCEDURE AddRow"),
        };
        var detail = new SqlDataSource(definition, procedureRuntime, new TestUsers(), [], procedures: bridge);
        Assert.Null(detail.Problem);
        var batch = new DataSourceDetailBatch(Guid.NewGuid(), detail, "masterId", [
            new(RowOperation.Create, null, null, Json(new { title = "First" })),
            new(RowOperation.Create, null, null, Json(new { title = "Second" })),
        ], 100, Context(Owner));
        var result = await master.SaveWithDetailsAsync(null, Json(new { title = "Procedure master" }), null, [batch], Context(Owner), default);
        Assert.Equal(status, result.Status);
        Assert.Equal((long)masters, Count("TITLE = 'Procedure master'"));
        Assert.Equal((long)details, Scalar("SELECT COUNT(*) FROM PROCEDURE_ROWS"));
        if (status == 200)
        {
            Assert.Equal(2, result.Details![0].Rows!.Count);
            Assert.All(result.Details[0].Rows!, row => Assert.Equal(result.Master.Record!.Key, row.Values["masterId"]?.ToString()));
        }
        if (mode == "refusal") Assert.Equal(1, result.Refusal!.Index);
    }

    [Fact]
    public void Checksum_requires_a_lockable_target_for_procedure_sources()
    {
        var bridge = new DetailProcedures();
        var procedureRuntime = new DataSourceRuntime(services.GetRequiredService<IApplicationConnectionFactory>(),
            services.GetRequiredService<ILogger<DataSourceRuntime>>(), new FixedTime(Now), procedures: bridge);
        var definition = new DataSourceDefinition {
            Key = Guid.NewGuid(), Name = "Details", Alias = "details", Connection = "TasksDb", Source = "PROCEDURE ListRows",
            KeyColumns = ["ID"], Access = DataSourceAccess.NotPublic, AllowInsert = true, Concurrency = DataSourceConcurrency.Checksum,
            CustomStatements = new(Insert: "PROCEDURE AddRow"),
        };
        Assert.Contains(procedureRuntime.Validate(definition), error => error.Contains("lock", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_procedure_update_keeps_the_physical_targets_checksum_lock()
    {
        var bridge = new DetailProcedures();
        var procedureRuntime = new DataSourceRuntime(services.GetRequiredService<IApplicationConnectionFactory>(),
            services.GetRequiredService<ILogger<DataSourceRuntime>>(), new FixedTime(Now), procedures: bridge);
        var definition = Definition(Tasks(("customStatements", "-- update\nPROCEDURE UpdateTask")));
        var source = new SqlDataSource(definition, procedureRuntime, new TestUsers(), [], procedures: bridge);
        Assert.Null(source.Problem);
        var loaded = (await source.LoadAsync("1", Context(Owner), default)).Record!;
        var first = await source.UpdateAsync("1", Json(new { title = "First edit" }), loaded.Checksum, Context(Owner), default);
        var second = await source.UpdateAsync("1", Json(new { title = "Stale edit" }), loaded.Checksum, Context(Owner), default);
        Assert.Equal(200, first.Status);
        Assert.Equal(409, second.Status);
        Assert.Equal(1, bridge.Updates);
        Assert.Equal("First edit", Scalar("SELECT TITLE FROM TASKS WHERE TASK_ID = 1"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Procedure_master_and_table_detail_share_a_transaction(bool refuse)
    {
        Execute("""
            CREATE TABLE PROCEDURE_ROWS (ID INTEGER PRIMARY KEY, MASTER_ID INTEGER NOT NULL, TITLE TEXT NOT NULL);
            CREATE TABLE TABLE_DETAILS (ID INTEGER PRIMARY KEY, MASTER_ID INTEGER NOT NULL, TITLE TEXT NOT NULL);
            """);
        var bridge = new DetailProcedures();
        var procedureRuntime = new DataSourceRuntime(services.GetRequiredService<IApplicationConnectionFactory>(),
            services.GetRequiredService<ILogger<DataSourceRuntime>>(), new FixedTime(Now), procedures: bridge);
        var masterDefinition = new DataSourceDefinition {
            Key = Guid.NewGuid(), Name = "Master", Alias = "master", Connection = "TasksDb", Source = "PROCEDURE ListRows",
            KeyColumns = ["ID"], Access = DataSourceAccess.NotPublic, AllowInsert = true,
            CustomStatements = new(Insert: "PROCEDURE AddRow(masterId => 0)"),
        };
        var master = new SqlDataSource(masterDefinition, procedureRuntime, new TestUsers(), [], procedures: bridge);
        var detailDefinition = new DataSourceDefinition {
            Key = Guid.NewGuid(), Name = "Detail", Alias = "detail", Connection = "TasksDb", Source = "TABLE_DETAILS",
            KeyColumns = ["ID"], Access = DataSourceAccess.NotPublic, AllowInsert = true,
        };
        var policy = new Policy(request => !refuse || request.Action != DataSourceAction.Create);
        var detail = new SqlDataSource(detailDefinition, procedureRuntime, new TestUsers(), [policy], procedures: bridge);
        Assert.Null(master.Problem);
        Assert.Null(detail.Problem);
        var batch = new DataSourceDetailBatch(Guid.NewGuid(), detail, "masterId",
            [new(RowOperation.Create, null, null, Json(new { title = "Detail" }))], 100, Context(Owner));
        var result = await master.SaveWithDetailsAsync(null, Json(new { title = "Master" }), null, [batch], Context(Owner), default);
        Assert.Equal(refuse ? 403 : 200, result.Status);
        Assert.Equal(refuse ? 0L : 1L, Scalar("SELECT COUNT(*) FROM PROCEDURE_ROWS"));
        Assert.Equal(refuse ? 0L : 1L, Scalar("SELECT COUNT(*) FROM TABLE_DETAILS"));
    }

    [Fact]
    public async Task A_pushed_function_preserves_restrictions_report_markers_and_procedure_authorization()
    {
        var bridge = new FunctionProcedures();
        var procedureRuntime = new DataSourceRuntime(services.GetRequiredService<IApplicationConnectionFactory>(),
            services.GetRequiredService<ILogger<DataSourceRuntime>>(), new FixedTime(Now), procedures: bridge);
        var definition = new DataSourceDefinition {
            Key = Guid.NewGuid(), Name = "Numbers", Alias = "numbers", Connection = "TasksDb",
            Source = "PROCEDURE Numbers(numbers => :PARAM.data)", RowRestriction = "ID > :USER_KEY",
            Access = DataSourceAccess.NotPublic, KeyColumns = ["ID"], Mapping = [new("id", "ID", Kind: FieldKinds.Number)],
        };
        var queries = new DataSourceQueries(procedureRuntime, new TestUsers(), [], procedures: bridge);
        var result = await queries.QueryAsync(definition, Context(Owner, new() { ["data"] = "[1000,1002]" }));
        Assert.Equal(1002L, Assert.Single(result.Rows)["ID"]);
        Assert.Equal("[1000,1002]", bridge.Last!.Arguments["numbers"]);
        bridge.Deny = true;
        await Assert.ThrowsAsync<ProcedureAccessException>(() => queries.QueryAsync(definition, Context(Owner, new() { ["data"] = "[1000,1002]" })));
        var report = definition with { Source = "PROCEDURE Numbers(numbers => :REPORT.ids)" };
        Assert.Equal(["ids"], report.ReportNames());
        var projection = procedureRuntime.PrepareQuery(report, "{{RowRestriction}}");
        Assert.NotNull(projection);
        Assert.Contains("@ids", projection.Preview().Sql);
        await Assert.ThrowsAsync<ProcedureAccessException>(() => queries.AuthorizeAsync(report, Context(Owner), default));
        Assert.True(bridge.Last!.Deferred);
    }

    private sealed class FunctionProcedures : IProcedureBridge, IProcedureInvoker
    {
        public bool Deny { get; set; }
        public ProcedureInvocation? Last { get; private set; }
        public ProcedureDescription? Describe(string name) => name == "Numbers"
            ? new(name, "1", "TasksDb", true, true, [new("numbers", "text", true, false, true, false, false)], []) : null;
        public string RenderFunction(string name, IReadOnlyList<ProcedureBoundArgument> arguments)
            => "(SELECT CAST(value AS INTEGER) AS ID FROM json_each(" + Assert.Single(arguments).Parameter + "))";
        public Task AuthorizeAsync(ProcedureInvocation invocation, CancellationToken cancellationToken = default)
        {
            Last = invocation;
            return Deny ? Task.FromException(new ProcedureAccessException("Denied")) : Task.CompletedTask;
        }
        public Task<ProcedureResult> InvokeAsync(ProcedureInvocation invocation, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private sealed class DetailProcedures : IProcedureBridge, IProcedureInvoker
    {
        public string Mode { get; init; } = "success";
        public int Updates { get; private set; }
        public ProcedureDescription? Describe(string name) => name switch {
            "ListRows" => new(name, "1", null, true, false,
                [new("id", "int", true, false, false, false, false), new("masterId", "int", true, false, false, false, false)],
                [new("ID", "number"), new("MASTER_ID", "number"), new("TITLE", "text")]),
            "AddRow" => new(name, "1", null, true, false,
                [new("id", "int", false, true, false, false, false), new("masterId", "int", true, false, true, false, false),
                    new("title", "text", true, false, true, false, false)], []),
            "UpdateTask" => new(name, "1", null, true, false,
                [new("taskId", "int", true, false, true, false, false), new("title", "text", true, false, true, false, false)], []),
            _ => null,
        };
        public string RenderFunction(string name, IReadOnlyList<ProcedureBoundArgument> arguments) => throw new NotSupportedException();
        public Task AuthorizeAsync(ProcedureInvocation invocation, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public async Task<ProcedureResult> InvokeAsync(ProcedureInvocation invocation, CancellationToken cancellationToken = default)
        {
            using var command = invocation.DbConnection!.CreateCommand();
            command.Transaction = invocation.Transaction;
            void Add(string name, object? value)
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = name;
                parameter.Value = value ?? DBNull.Value;
                command.Parameters.Add(parameter);
            }
            if (invocation.Name == "UpdateTask")
            {
                command.CommandText = "UPDATE TASKS SET TITLE = @title WHERE TASK_ID = @id";
                Add("@title", invocation.Arguments["title"]); Add("@id", invocation.Arguments["taskId"]);
                await command.ExecuteNonQueryAsync(cancellationToken);
                Updates++;
                return new([], new Dictionary<string, object?>());
            }
            if (invocation.Name == "AddRow")
            {
                if (Mode == "refusal" && Equals(invocation.Arguments["title"], "Second")) throw new ProcedureRefusal("The second row was refused.", "title");
                command.CommandText = "INSERT INTO PROCEDURE_ROWS (MASTER_ID, TITLE) VALUES (@master, @title); SELECT last_insert_rowid();";
                Add("@master", invocation.Arguments["masterId"]); Add("@title", invocation.Arguments["title"]);
                var id = await command.ExecuteScalarAsync(cancellationToken);
                return new([], new Dictionary<string, object?> { ["id"] = id });
            }
            command.CommandText = "SELECT ID, MASTER_ID, TITLE FROM PROCEDURE_ROWS WHERE (@id IS NULL OR ID = @id) AND (@master IS NULL OR MASTER_ID = @master)";
            Add("@id", invocation.Arguments.GetValueOrDefault("id")); Add("@master", invocation.Arguments.GetValueOrDefault("masterId"));
            var rows = new List<IReadOnlyDictionary<string, object?>>();
            using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                rows.Add(new Dictionary<string, object?> { ["ID"] = reader.GetValue(0), ["MASTER_ID"] = Mode == "wrong scope" ? -1 : reader.GetValue(1), ["TITLE"] = reader.GetValue(2) });
            return new(rows, new Dictionary<string, object?>());
        }
    }
}
