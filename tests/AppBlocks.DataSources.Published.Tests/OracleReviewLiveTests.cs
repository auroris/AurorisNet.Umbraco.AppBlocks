using System.Data.Common;
using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.Databases;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Oracle.ManagedDataAccess.Client;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>
/// Opt-in tests of the Oracle questions the December 2026 review left open, against the schema in APPBLOCKS_ORACLE_CONNECTION
/// (Oracle 11.2 or later). Each test creates uniquely named objects, refuses to run when one of the names is taken, and drops them.
/// </summary>
public sealed class OracleReviewLiveTests(ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory(Explicit = true)]
    [InlineData("oracle11g")]
    [InlineData("oracle")]
    public async Task Number_wider_than_28_digits_is_a_refused_read(string providerName)
    {
        await using var live = await OracleLive.StartAsync(providerName, output);
        var table = await live.CreateTableAsync("ID NUMBER(10) PRIMARY KEY, TITLE VARCHAR2(50 CHAR) NOT NULL, AMOUNT NUMBER NULL");
        var view = await live.CreateAsync("VIEW", "V", name => $"CREATE VIEW {name} AS SELECT ID, TITLE, AMOUNT / 3 AS THIRD FROM {table}");
        await live.Execute($"INSERT INTO {table} (ID, TITLE, AMOUNT) VALUES (1, 'third', 1 / 3)");
        await live.Execute($"INSERT INTO {table} (ID, TITLE, AMOUNT) VALUES (2, 'whole', 100)");
        output.WriteLine($"Stored AMOUNT of row 1: {await live.Scalar($"SELECT TO_CHAR(AMOUNT) FROM {table} WHERE ID = 1")}");

        var tableSource = live.Source(live.Definition(new() { ["alias"] = "oraWide", ["source"] = table, ["keyColumns"] = "ID" }));
        var wide = await tableSource.LoadAsync("1", live.Context(), Ct);
        output.WriteLine($"Table read: {JsonSerializer.Serialize(wide)}");
        Assert.Equal(422, wide.Status);
        Assert.NotEmpty(wide.Errors!.SelectMany(error => error.Value));
        Assert.Equal(200, (await tableSource.LoadAsync("2", live.Context(), Ct)).Status);
        var rows = await tableSource.ListRowsAsync(new DataSourceScope("title", "third"), live.Context(), 10, Ct);
        Assert.Equal(422, rows.Status);

        var viewSource = live.Source(live.Definition(new() { ["alias"] = "oraWideView", ["source"] = $"SELECT ID, TITLE, THIRD FROM {view}", ["keyColumns"] = "ID" }));
        var third = await viewSource.LoadAsync("2", live.Context(), Ct);
        output.WriteLine($"View read: {JsonSerializer.Serialize(third)}");
        Assert.Equal(422, third.Status);
    }

    [Theory(Explicit = true)]
    [InlineData("oracle11g")]
    [InlineData("oracle")]
    public async Task Number_wider_than_28_digits_in_a_preview_or_shared_query_does_not_escape_as_a_cast_failure(string providerName)
    {
        await using var live = await OracleLive.StartAsync(providerName, output);
        var table = await live.CreateTableAsync("ID NUMBER(10) PRIMARY KEY, AMOUNT NUMBER NULL");
        await live.Execute($"INSERT INTO {table} (ID, AMOUNT) VALUES (1, 1 / 3)");
        var definition = live.Definition(new() { ["alias"] = "oraWideQuery", ["source"] = table, ["keyColumns"] = "ID" });

        // The preview and the shared read path (lists of values, schedules, API endpoints) answer what they catch: DbException and DataSourceException.
        var preview = await Record(() => new DataSourcePreview(live.Runtime).TestAsync(definition, live.User, new Dictionary<string, JsonElement>(), Ct));
        var query = await Record(() => live.Queries().QueryAsync(definition, live.Context(), ct: Ct));
        output.WriteLine($"Preview: {preview?.GetType().FullName}: {preview?.Message}");
        output.WriteLine($"Query: {query?.GetType().FullName}: {query?.Message}");
        Assert.True(preview is null, $"The preview threw {preview}");
        Assert.True(query is null or DbException or DataSourceException, $"The shared query threw {query}");
    }

    [Theory(Explicit = true)]
    [InlineData("oracle11g")]
    [InlineData("oracle")]
    public async Task Text_param_compares_with_a_DATE_column_under_the_default_date_format(string providerName)
    {
        await using var live = await OracleLive.StartAsync(providerName, output);
        var table = await live.CreateTableAsync("ID NUMBER(10) PRIMARY KEY, TITLE VARCHAR2(50 CHAR) NOT NULL, DUE_DATE DATE NULL");
        await live.Execute($"INSERT INTO {table} (ID, TITLE, DUE_DATE) VALUES (1, 'christmas eve', DATE '2026-12-24')");
        await live.Execute($"INSERT INTO {table} (ID, TITLE, DUE_DATE) VALUES (2, 'new year', DATE '2027-01-01')");
        output.WriteLine($"Session NLS_DATE_FORMAT: {await live.Scalar("SELECT VALUE FROM NLS_SESSION_PARAMETERS WHERE PARAMETER = 'NLS_DATE_FORMAT'")}");
        // The documented forms: a date with TO_DATE, a date and time with TO_TIMESTAMP, each with its format written out.
        var date = live.Definition(new() {
            ["alias"] = "oraDateParam", ["keyColumns"] = "ID",
            ["source"] = $"SELECT ID, TITLE FROM {table} WHERE DUE_DATE = TO_DATE(:PARAM.due, 'YYYY-MM-DD')",
        });
        live.AssertValid(date);
        var rows = await live.Queries().QueryAsync(date, live.Context(new() { ["due"] = "2026-12-24" }), ct: Ct);
        Assert.Equal("christmas eve", (string)Assert.Single(rows.Rows)["TITLE"]!);

        var moment = live.Definition(new() {
            ["alias"] = "oraTimestampParam", ["keyColumns"] = "ID",
            ["source"] = $"""SELECT ID, TITLE FROM {table} WHERE DUE_DATE >= TO_TIMESTAMP(:PARAM.from, 'YYYY-MM-DD"T"HH24:MI:SS')""",
        });
        live.AssertValid(moment);
        var later = await live.Queries().QueryAsync(moment, live.Context(new() { ["from"] = "2026-12-24T00:00:01" }), ct: Ct);
        Assert.Equal("new year", (string)Assert.Single(later.Rows)["TITLE"]!);
        var from = await live.Queries().QueryAsync(moment, live.Context(new() { ["from"] = "2026-12-24T00:00:00" }), ct: Ct);
        Assert.Equal(2, from.Rows.Count);

        // The bare comparison reads the text with the session's NLS_DATE_FORMAT; where that does not match, the read is refused, not thrown.
        var bare = live.Definition(new() { ["alias"] = "oraBareDateParam", ["source"] = $"SELECT ID, TITLE FROM {table} WHERE DUE_DATE = :PARAM.due", ["keyColumns"] = "ID" });
        live.AssertValid(bare);
        var refused = await live.Source(bare).LoadAsync("1", live.Context(new() { ["due"] = "2026-12-24" }), Ct);
        output.WriteLine($"Bare comparison: {JsonSerializer.Serialize(refused)}");
        Assert.Equal(422, refused.Status);
        var query = await Record(() => live.Queries().QueryAsync(bare, live.Context(new() { ["due"] = "2026-12-24" }), ct: Ct));
        output.WriteLine($"Bare comparison through the shared query: {query?.GetType().FullName}: {query?.Message}");
        Assert.True(query is null or DbException or DataSourceException, $"The shared query threw {query}");
    }

    [Theory(Explicit = true)]
    [InlineData("oracle11g")]
    [InlineData("oracle")]
    public async Task Timestamp_with_time_zone_reads_back_the_instant_it_wrote(string providerName)
    {
        await using var live = await OracleLive.StartAsync(providerName, output);
        var sequence = await live.CreateAsync("SEQUENCE", "S", name => $"CREATE SEQUENCE {name} START WITH 10 INCREMENT BY 1 NOCACHE");
        var table = await live.CreateTableAsync("ID NUMBER(10) PRIMARY KEY, AT_TZ TIMESTAMP WITH TIME ZONE NULL");
        await live.Execute($"INSERT INTO {table} (ID, AT_TZ) VALUES (1, TIMESTAMP '2026-01-10 12:00:00 -07:00')");
        var definition = live.Definition(new() {
            ["alias"] = "oraTstz", ["source"] = table, ["keyColumns"] = "ID", ["allowInsert"] = "1", ["allowUpdate"] = "1",
            ["keySequences"] = JsonSerializer.Serialize(new Dictionary<string, string> { ["ID"] = sequence }),
        });
        live.AssertValid(definition);
        var source = live.Source(definition);
        Assert.Equal("datetime", Assert.Single(source.Fields, field => field.Key == "atTz").Kind);

        var stored = await source.LoadAsync("1", live.Context(), Ct);
        Assert.True(stored.Status == 200, JsonSerializer.Serialize(stored));
        output.WriteLine($"Loaded {stored.Record!.Values["atTz"]} for TIMESTAMP '2026-01-10 12:00:00 -07:00'");
        Assert.Equal(DateTimeOffset.Parse("2026-01-10T19:00:00Z", CultureInfo.InvariantCulture),
            DateTimeOffset.Parse((string)stored.Record.Values["atTz"]!, CultureInfo.InvariantCulture));

        var written = DateTimeOffset.Parse("2026-06-15T08:00:00+05:00", CultureInfo.InvariantCulture);
        var created = await source.CreateAsync(JsonSerializer.SerializeToElement(new { atTz = "2026-06-15T08:00:00+05:00" }), live.Context(), Ct);
        Assert.True(created.Status == 200, JsonSerializer.Serialize(created));
        var key = created.Record!.Key;
        output.WriteLine($"Stored {await live.Scalar($"SELECT TO_CHAR(AT_TZ, 'YYYY-MM-DD HH24:MI:SS TZH:TZM') FROM {table} WHERE ID = {key}")}; read back {created.Record.Values["atTz"]}");
        Assert.Equal("2026-06-15 03:00:00", await live.Scalar($"SELECT TO_CHAR(SYS_EXTRACT_UTC(AT_TZ), 'YYYY-MM-DD HH24:MI:SS') FROM {table} WHERE ID = {key}"));
        Assert.Equal(written, DateTimeOffset.Parse((string)created.Record.Values["atTz"]!, CultureInfo.InvariantCulture));
        var loaded = await source.LoadAsync(key!, live.Context(), Ct);
        Assert.Equal(written, DateTimeOffset.Parse((string)loaded.Record!.Values["atTz"]!, CultureInfo.InvariantCulture));
    }

    [Theory(Explicit = true)]
    [InlineData("oracle11g")]
    [InlineData("oracle")]
    public async Task Varchar2_byte_column_answers_multibyte_text_that_fits_in_characters_but_not_bytes(string providerName)
    {
        await using var live = await OracleLive.StartAsync(providerName, output);
        var charset = (string?)await live.Scalar("SELECT VALUE FROM NLS_DATABASE_PARAMETERS WHERE PARAMETER = 'NLS_CHARACTERSET'");
        output.WriteLine($"Database character set: {charset}");
        if (charset is not ("AL32UTF8" or "UTF8")) Assert.Skip($"The database character set {charset} is not a multibyte Unicode set.");
        var sequence = await live.CreateAsync("SEQUENCE", "S", name => $"CREATE SEQUENCE {name} START WITH 1 INCREMENT BY 1 NOCACHE");
        var table = await live.CreateTableAsync("ID NUMBER(10) PRIMARY KEY, NAME_B VARCHAR2(10 BYTE) NULL");
        var definition = live.Definition(new() {
            ["alias"] = "oraBytes", ["source"] = table, ["keyColumns"] = "ID", ["allowInsert"] = "1",
            ["keySequences"] = JsonSerializer.Serialize(new Dictionary<string, string> { ["ID"] = sequence }),
        });
        live.AssertValid(definition);
        var source = live.Source(definition);
        output.WriteLine($"Field maximum length: {Assert.Single(source.Fields, field => field.Key == "nameB").MaxLength}");

        var ascii = await source.CreateAsync(JsonSerializer.SerializeToElement(new { nameB = "abcdefghij" }), live.Context(), Ct);
        Assert.True(ascii.Status == 200, JsonSerializer.Serialize(ascii));
        // Three characters of three bytes each: nine bytes, which fit.
        var fits = await source.CreateAsync(JsonSerializer.SerializeToElement(new { nameB = "東京都" }), live.Context(), Ct);
        Assert.True(fits.Status == 200, JsonSerializer.Serialize(fits));
        Assert.Equal("東京都", fits.Record!.Values["nameB"]);
        // Four characters, twelve bytes: within the column's ten in characters, over it in bytes.
        const string tooLong = "東京東京";
        Assert.True(Encoding.UTF8.GetByteCount(tooLong) > 10 && tooLong.Length <= 10);
        var refused = await source.CreateAsync(JsonSerializer.SerializeToElement(new { nameB = tooLong }), live.Context(), Ct);
        output.WriteLine($"Twelve bytes: {JsonSerializer.Serialize(refused)}");
        Assert.Equal(422, refused.Status);
        Assert.Equal(2m, Convert.ToDecimal(await live.Scalar($"SELECT COUNT(*) FROM {table}"), CultureInfo.InvariantCulture));
        Assert.True(refused.Errors!.ContainsKey("nameB"), $"The refusal does not name the field: {JsonSerializer.Serialize(refused.Errors)}");
    }

    [Theory(Explicit = true)]
    [InlineData("oracle11g")]
    [InlineData("oracle")]
    public async Task Block_comments_end_at_the_first_close_as_the_server_reads_them(string providerName)
    {
        await using var live = await OracleLive.StartAsync(providerName, output);
        var table = await live.CreateTableAsync("ID NUMBER(10) PRIMARY KEY, TITLE VARCHAR2(50 CHAR) NOT NULL");
        await live.Execute($"INSERT INTO {table} (ID, TITLE) VALUES (1, 'one')");
        await live.Execute($"INSERT INTO {table} (ID, TITLE) VALUES (2, 'two')");

        // Oracle ends the comment at the first */, so the WHERE that follows is code and filters the rows.
        var notNested = $"SELECT ID, TITLE FROM {table} /* /* */ WHERE ID > 1";
        Assert.Equal("two", await live.Scalar(notNested.Replace("ID, TITLE", "TITLE", StringComparison.Ordinal)));
        var definition = live.Definition(new() { ["alias"] = "oraComments", ["source"] = notNested, ["keyColumns"] = "ID" });
        live.AssertValid(definition);
        var rows = await live.Queries().QueryAsync(definition, live.Context(), ct: Ct);
        Assert.Equal("two", (string)Assert.Single(rows.Rows)["TITLE"]!);

        // A semicolon after the first */ is code to Oracle, and the guard refuses a second statement.
        var twoStatements = $"SELECT ID, TITLE FROM {table} /* /* */ ; SELECT 1 FROM DUAL */";
        var serverError = await Assert.ThrowsAsync<OracleException>(() => live.Scalar(twoStatements));
        output.WriteLine($"Server: ORA-{serverError.Number:00000} {serverError.Message}");
        var refused = live.Definition(new() { ["alias"] = "oraCommentsTwo", ["source"] = twoStatements, ["keyColumns"] = "ID" });
        Assert.Contains(live.Runtime.Validate(refused), error => error.Contains("one statement", StringComparison.Ordinal));
    }

    [Fact(Explicit = true)]
    public async Task Application_schema_scripts_with_CRLF_line_endings_run_PLSQL_blocks_and_are_idempotent()
    {
        await using var live = await OracleLive.StartAsync("oracle", output);
        var table = live.Name("T");
        var view = live.Name("V");
        var versions = live.Name("SCH");
        await live.ReserveAsync(table, "TABLE");
        await live.ReserveAsync(view, "VIEW");
        await live.ReserveAsync(versions, "TABLE");
        var root = SiteDiagnostics.CreateTempSubdirectory("oracle-crlf-").FullName;
        try
        {
            Write(Path.Combine(root, "oracle", "001-tables.sql"), $"""
                -- Each block passes over an object that is already there.
                BEGIN
                    EXECUTE IMMEDIATE 'CREATE TABLE {table} (ID NUMBER(10) PRIMARY KEY, NAME VARCHAR2(50 CHAR) NOT NULL)';
                EXCEPTION WHEN OTHERS THEN IF SQLCODE != -955 THEN RAISE; END IF;
                END;
                /
                CREATE OR REPLACE VIEW {view} AS SELECT NAME FROM {table}
                /
                DECLARE
                    present NUMBER;
                BEGIN
                    SELECT COUNT(*) INTO present FROM USER_TAB_COLUMNS WHERE TABLE_NAME = '{table}' AND COLUMN_NAME = 'NOTE';
                    IF present = 0 THEN
                        EXECUTE IMMEDIATE 'ALTER TABLE {table} ADD (NOTE VARCHAR2(100 CHAR) NULL)';
                    END IF;
                END;
                /
                """);
            Write(Path.Combine(root, "oracle", "migrations", "001-seed.sql"), $"""
                INSERT INTO {table} (ID, NAME) VALUES (1, 'Seeded once')
                /
                BEGIN
                    UPDATE {table} SET NOTE = 'once' WHERE ID = 1;
                END;
                /
                """);
            Assert.Contains("\r\n", File.ReadAllText(Path.Combine(root, "oracle", "001-tables.sql")), StringComparison.Ordinal);
            var schema = ApplicationSchema.FromDirectory(root, "crlf").RecordIn(versions);
            live.Created.Add(("TABLE", versions));
            live.Created.Add(("TABLE", table));
            live.Created.Add(("VIEW", view));
            // Two connection strings to one schema are two memo entries, so the second ensure runs every block again.
            foreach (var timeout in new[] { 10, 11 })
            {
                await using var connection = new OracleConnection(new OracleConnectionStringBuilder(live.ConnectionString) { ConnectionTimeout = timeout }.ConnectionString);
                await connection.OpenAsync(Ct);
                await ApplicationDatabase.EnsureAsync(connection, schema, Ct);
            }
            Assert.Equal(1m, Convert.ToDecimal(await live.Scalar($"SELECT COUNT(*) FROM USER_VIEWS WHERE VIEW_NAME = '{view}'"), CultureInfo.InvariantCulture));
            Assert.Equal(1m, Convert.ToDecimal(await live.Scalar($"SELECT COUNT(*) FROM USER_TAB_COLUMNS WHERE TABLE_NAME = '{table}' AND COLUMN_NAME = 'NOTE'"), CultureInfo.InvariantCulture));
            Assert.Equal(1m, Convert.ToDecimal(await live.Scalar($"SELECT COUNT(*) FROM {table} WHERE NAME = 'Seeded once' AND NOTE = 'once'"), CultureInfo.InvariantCulture));
            Assert.Equal(1m, Convert.ToDecimal(await live.Scalar($"SELECT COUNT(*) FROM {versions} WHERE SCRIPT = 'crlf/migrations/001-seed.sql'"), CultureInfo.InvariantCulture));
        }
        finally { Directory.Delete(root, recursive: true); }

        static void Write(string path, string content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content.ReplaceLineEndings("\r\n"));
        }
    }

    private static async Task<Exception?> Record(Func<Task> action)
    {
        try { await action(); return null; }
        catch (Exception error) { return error; }
    }

    /// <summary>The data source services pointed at the test schema through a registered "OracleLive" connection, and the objects a test created.</summary>
    private sealed class OracleLive : IAsyncDisposable
    {
        private readonly string suffix = Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
        private ServiceProvider services = null!;
        private OracleConnection database = null!;

        public string ConnectionString { get; private set; } = null!;
        public DataSourceRuntime Runtime { get; private set; } = null!;
        public DataSourceUser User { get; } = new("oracle-test", null, "owner", null, [], false);
        public List<(string Kind, string Name)> Created { get; } = [];

        public static async Task<OracleLive> StartAsync(string providerName, ITestOutputHelper output)
        {
            var supplied = Environment.GetEnvironmentVariable("APPBLOCKS_ORACLE_CONNECTION");
            Assert.False(string.IsNullOrWhiteSpace(supplied), "Set APPBLOCKS_ORACLE_CONNECTION to a disposable Oracle schema with CREATE TABLE, CREATE VIEW, CREATE SEQUENCE and a tablespace quota.");
            var live = new OracleLive { ConnectionString = new OracleConnectionStringBuilder(supplied) { Pooling = false, ConnectionTimeout = 10 }.ConnectionString };
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
                ["ConnectionStrings:OracleLive"] = live.ConnectionString,
                ["ConnectionStrings:OracleLive_ProviderName"] = providerName,
            }).Build();
            var collection = new ServiceCollection();
            collection.AddLogging();
            collection.AddSingleton<IConfiguration>(configuration);
            collection.AddTestConnections(_ => { });
            collection.AddSingleton<DataSourceRuntime>();
            live.services = collection.BuildServiceProvider();
            live.Runtime = live.services.GetRequiredService<DataSourceRuntime>();
            live.database = new OracleConnection(live.ConnectionString);
            await live.database.OpenAsync(Ct);
            output.WriteLine($"Server {live.database.ServerVersion}; configured mode {providerName}; driver {live.database.GetType().Assembly.GetName().Version}");
            return live;
        }

        public string Name(string kind) => $"AB_ORA_{kind}_{suffix}";

        /// <summary>Refuses to go on when the name is already taken in the schema.</summary>
        public async Task ReserveAsync(string name, string kind)
        {
            var existing = Convert.ToDecimal(await Scalar($"SELECT COUNT(*) FROM USER_OBJECTS WHERE OBJECT_NAME = '{name}'"), CultureInfo.InvariantCulture);
            Assert.True(existing == 0, $"{kind} {name} already exists. Supply a schema without it.");
        }

        public async Task<string> CreateAsync(string kind, string code, Func<string, string> sql)
        {
            var name = Name(code);
            await ReserveAsync(name, kind);
            await Execute(sql(name));
            Created.Add((kind, name));
            return name;
        }

        public Task<string> CreateTableAsync(string columns) => CreateAsync("TABLE", "T", name => $"CREATE TABLE {name} ({columns})");

        public DataSourceDefinition Definition(Dictionary<string, object?> values)
        {
            values.TryAdd("access", "Public");
            values.TryAdd("connection", "OracleLive");
            var errors = new List<string>();
            var definition = DataSourceDefinition.Read(Guid.NewGuid(), "Oracle review live test", name => values.GetValueOrDefault(name), _ => [], errors);
            Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
            return Assert.IsType<DataSourceDefinition>(definition);
        }

        public void AssertValid(DataSourceDefinition definition)
        {
            var errors = Runtime.Validate(definition);
            Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
        }

        public SqlDataSource Source(DataSourceDefinition definition)
        {
            var source = new SqlDataSource(definition, Runtime, new Users(User), []);
            Assert.True(source.Problem is null, source.Problem);
            return source;
        }

        public DataSourceQueries Queries() => new(Runtime, new Users(User), []);

        public FormExecutionContext Context(Dictionary<string, string>? parameters = null) => new(
            new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, User.Key)], IdentityConstants.ApplicationScheme)),
            Guid.NewGuid(), Guid.NewGuid(), "1", Guid.NewGuid().ToString(), parameters);

        public async Task Execute(string sql)
        {
            await using var command = database.CreateCommand();
            command.CommandText = sql;
            command.CommandTimeout = 30;
            await command.ExecuteNonQueryAsync(Ct);
        }

        public async Task<object?> Scalar(string sql)
        {
            await using var command = database.CreateCommand();
            command.CommandText = sql;
            command.CommandTimeout = 30;
            var result = await command.ExecuteScalarAsync(Ct);
            return result is DBNull ? null : result;
        }

        public async ValueTask DisposeAsync()
        {
            var failures = new List<Exception>();
            foreach (var (kind, name) in Created.AsEnumerable().Reverse())
            {
                try
                {
                    await using var command = database.CreateCommand();
                    command.CommandText = $"DROP {kind} {name}" + (kind == "TABLE" ? " PURGE" : "");
                    await command.ExecuteNonQueryAsync(CancellationToken.None);
                }
                catch (OracleException error) when (error.Number == 942) { } // The scenario stopped before creating this object.
                catch (Exception error) { failures.Add(error); }
            }
            await database.DisposeAsync();
            await services.DisposeAsync();
            if (failures.Count > 0) throw new AggregateException("Could not remove all Oracle live-test objects.", failures);
        }
    }

    private sealed class Users(DataSourceUser user) : IDataSourceUserResolver
    {
        public Task<DataSourceUser?> ResolveAsync(ClaimsPrincipal principal, CancellationToken ct) => Task.FromResult<DataSourceUser?>(user);
    }
}
