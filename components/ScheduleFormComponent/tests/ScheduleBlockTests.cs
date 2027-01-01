using AurorisNet.AppBlocks.Setup;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Forms;
using AurorisNet.AppBlocks.Schedules;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>
/// Publishing a Schedule block: its sources must exist and carry the expected columns, its settings must be in range,
/// and the block is accepted at the page level, in content areas and inside forms. The catalogue's part is stood in for
/// by a dictionary of schemas.
/// </summary>
public sealed class ScheduleBlockTests
{
    private static ScheduleSettings Settings(string rows = "rooms", string bars = "stays") => new(null, null, rows, bars, 7, 14, ScheduleScale.Days, null);

    // Column names and field aliases, as the resolver lists them for a data source; a report definition lists column names only.
    private static readonly Dictionary<string, ScheduleValidation.SourceSchema?> Catalogue = new(StringComparer.OrdinalIgnoreCase)
    {
        ["rooms"] = new(["ROOM_NO", "key", "ROOM_NAME", "label", "BUILDING", "group"]),
        ["stays"] = new(["KEY", "ROW", "START", "END", "LABEL", "KIND", "LINK"]),
        ["repairs"] = new(["KEY", "ROW", "START", "LABEL"]),
        ["offline"] = new(null),
    };
    private static ScheduleValidation.SourceSchema? Schema(string alias) => Catalogue.GetValueOrDefault(alias);

    [Fact]
    public void Sources_must_exist_and_carry_the_expected_columns()
    {
        Assert.Empty(ScheduleValidation.Validate(Settings(), Schema));
        Assert.Contains(ScheduleValidation.Validate(Settings(bars: "repairs"), Schema), error => error.Contains("'repairs' has no column end, kind, link"));
        Assert.Contains(ScheduleValidation.Validate(Settings(rows: "stays"), Schema), error => error.Contains("'stays' has no column group; its rows need key, label and group"));
        Assert.Contains(ScheduleValidation.Validate(Settings(rows: "nowhere"), Schema), error => error.Contains("'nowhere' is not a published report definition with a data source or a published data source"));
        Assert.Contains(ScheduleValidation.Validate(Settings(bars: "offline"), Schema), error => error.Contains("'offline' cannot read its database schema"));
        Assert.Contains(ScheduleValidation.Validate(Settings(rows: ""), Schema), error => error.StartsWith("Select the schedule's rows source"));
        // Without a catalogue only the settings are judged.
        Assert.Empty(ScheduleValidation.Validate(Settings(rows: "nowhere"), null));
        Assert.Contains(ScheduleValidation.Validate(Settings() with { DaysBefore = -1 }, Schema), error => error.Contains("days before and after today"));
        Assert.Contains(ScheduleValidation.Validate(Settings() with { DaysAfter = 401 }, Schema), error => error.Contains("from 0 to 400"));
        Assert.Contains(ScheduleValidation.Validate(Settings(), Schema, "weeks"), error => error.Contains("Days or Hours"));
        Assert.Empty(ScheduleValidation.Validate(Settings(), Schema, "hours"));
    }

    [Fact]
    public async Task Publishing_accepts_the_sample_schedule_at_the_page_level_and_in_website_content()
    {
        using var provider = Services();
        using var scope = provider.CreateScope();
        var validator = scope.ServiceProvider.GetRequiredService<AppBlocksValidator>();
        await validator.LoadAsync();
        var page = BlockPages.Schedule().ToJsonString();
        Assert.Empty(validator.Validate(page));
        Assert.Empty(validator.Validate(page));
        // Inside a form the block is content like an Attachments block.
        var form = BlockPages.OrdersForm();
        var schedule = JsonNode.Parse(page)!["contentData"]![0]!.DeepClone();
        form["contentData"]!.AsArray().Add(schedule);
        form["expose"]!.AsArray().Add(new JsonObject { ["contentKey"] = schedule["key"]!.GetValue<string>(), ["culture"] = null, ["segment"] = null });
        form["layout"]!["Umbraco.BlockGrid"]![0]!["areas"]![0]!["items"]!.AsArray().Add(new JsonObject {
            ["areas"] = new JsonArray(), ["columnSpan"] = 12, ["contentKey"] = schedule["key"]!.GetValue<string>(), ["rowSpan"] = 1, ["settingsKey"] = null,
        });
        Assert.Empty(validator.Validate(form.ToJsonString()));
        // The settings are judged even without a catalogue: a schedule without a rows source is refused.
        var broken = JsonNode.Parse(page)!;
        foreach (var value in broken["contentData"]![0]!["values"]!.AsArray()) if (value!["alias"]!.GetValue<string>() == ScheduleSettings.RowsSourceAlias) value["value"] = "";
        Assert.Contains(validator.Validate(broken.ToJsonString()), error => error.StartsWith("Select the schedule's rows source"));
    }

    [Fact]
    public void The_schedule_type_keeps_its_key_and_its_settings_in_order()
    {
        var key = BlockDefinitionKeys.Key(BlockDefinitionKeys.ScheduleAlias).ToString();
        var type = new AurorisNet.AppBlocks.Setup.PackageDefinitions(typeof(ScheduleSettings).Assembly).Definitions("ContentTypes").Single(definition => PackageDefinitions.Alias(definition) == BlockDefinitionKeys.ScheduleAlias);
        Assert.Equal(key, PackageDefinitions.Key(type).ToString());
        Assert.Equal(BlockDefinitionKeys.ScheduleAlias, PackageDefinitions.Alias(type));
        var aliases = type.Element("GenericProperties")!.Elements("GenericProperty").Select(p => p.Element("Alias")!.Value).ToArray();
        Assert.Equal(new[] { ScheduleSettings.HeadingAlias, ScheduleSettings.HelpAlias, ScheduleSettings.RowsSourceAlias, ScheduleSettings.BarsSourceAlias,
            ScheduleSettings.DaysBeforeAlias, ScheduleSettings.DaysAfterAlias, ScheduleSettings.ColumnsAlias, ScheduleSettings.LinkTemplateAlias, "linkPage", ScheduleSettings.HideEmptyRowsAlias, BlockConditions.Visibility, BlockConditions.Security }, aliases);
    }

    [Fact]
    public async Task Report_backed_schedule_sources_refuse_anonymous_and_unauthorized_readers_even_when_underlying_source_is_public()
    {
        var dbPath = Path.Combine(SiteDiagnostics.CreateTempSubdirectory("schedule-report-auth-").FullName, "schedule.db");
        using (var init = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath};Pooling=False"))
        {
            init.Open();
            using var cmd = init.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE ROOMS (KEY TEXT PRIMARY KEY, LABEL TEXT NOT NULL, "GROUP" TEXT NULL);
                INSERT INTO ROOMS VALUES ('r1', 'Room 1', 'North');
                CREATE TABLE STAYS (KEY TEXT PRIMARY KEY, ROW TEXT NOT NULL, START TEXT NOT NULL, END TEXT NULL, LABEL TEXT NOT NULL, KIND TEXT NULL, LINK TEXT NULL);
                INSERT INTO STAYS VALUES ('s1', 'r1', '2026-05-01', '2026-05-03', 'Booking', 'Confirmed', NULL);
                """;
            cmd.ExecuteNonQuery();
        }
        using var sp = Connected(dbPath);
        var rowsDef = new AurorisNet.AppBlocks.DataSources.DataSourceDefinition {
            Key = Guid.NewGuid(), Name = "Rooms", Alias = "public.rooms", Connection = "App", Source = "ROOMS", KeyColumns = ["KEY"],
            Access = AurorisNet.AppBlocks.DataSources.DataSourceAccess.Public,
        };
        var barsDef = new AurorisNet.AppBlocks.DataSources.DataSourceDefinition {
            Key = Guid.NewGuid(), Name = "Stays", Alias = "public.stays", Connection = "App", Source = "STAYS", KeyColumns = ["KEY"],
            Access = AurorisNet.AppBlocks.DataSources.DataSourceAccess.Public,
        };
        var provider = new GroupReportProvider(rowsDef, barsDef, allowedRole: "writers");
        var scheduleQueries = Queries(sp, provider, Microsoft.Extensions.Logging.Abstractions.NullLogger<ScheduleQueries>.Instance);
        var window = new ScheduleWindow(new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 7), ScheduleScale.Days, new DateTime(2026, 5, 2));

        // Direct public data sources allow anonymous read.
        var directSettings = Settings("direct-rooms", "direct-stays");
        Assert.True(await scheduleQueries.AllowsAnonymousReadAsync(directSettings));
        var directAnonymous = await scheduleQueries.LoadAsync(directSettings, window, AppPageAccess.Anonymous, Guid.NewGuid(), Guid.NewGuid(), null, default);
        Assert.Null(directAnonymous.Problem);
        Assert.Single(directAnonymous.Rows!.Rows);

        // Report-backed sources over the same Public data sources deny anonymous read and out-of-group members.
        var reportSettings = Settings("report-rooms", "direct-stays");
        Assert.False(await scheduleQueries.AllowsAnonymousReadAsync(reportSettings));
        var reportAnonymous = await scheduleQueries.LoadAsync(reportSettings, window, AppPageAccess.Anonymous, Guid.NewGuid(), Guid.NewGuid(), null, default);
        Assert.Equal("You do not have access to this schedule's data.", reportAnonymous.Problem);
        Assert.Null(reportAnonymous.Rows);

        var reviewer = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new(System.Security.Claims.ClaimTypes.NameIdentifier, "reviewer"), new(System.Security.Claims.ClaimTypes.Role, "reviewers")], "test"));
        var denied = await scheduleQueries.LoadAsync(reportSettings, window, reviewer, Guid.NewGuid(), Guid.NewGuid(), null, default);
        Assert.Equal("You do not have access to this schedule's data.", denied.Problem);
        Assert.Null(denied.Rows);

        var writer = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new(System.Security.Claims.ClaimTypes.NameIdentifier, "writer"), new(System.Security.Claims.ClaimTypes.Role, "writers")], "test"));
        var allowed = await scheduleQueries.LoadAsync(reportSettings, window, writer, Guid.NewGuid(), Guid.NewGuid(), null, default);
        Assert.Null(allowed.Problem);
        Assert.Single(allowed.Rows!.Rows);
        Assert.Single(allowed.Bars!.Rows);
    }

    [Fact]
    public async Task A_schedule_that_cannot_be_read_says_so_in_the_pages_language_and_logs_the_reason()
    {
        var dbPath = Path.Combine(SiteDiagnostics.CreateTempSubdirectory("schedule-outage-").FullName, "schedule.db");
        AurorisNet.AppBlocks.DataSources.DataSourceDefinition Source(string table) => new() {
            Key = Guid.NewGuid(), Name = table, Alias = table, Connection = "App", Source = table, KeyColumns = ["KEY"],
            Access = AurorisNet.AppBlocks.DataSources.DataSourceAccess.Public,
        };
        using (var init = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath};Pooling=False"))
        {
            init.Open();
            using var cmd = init.CreateCommand();
            cmd.CommandText = "CREATE TABLE STAYS (KEY TEXT PRIMARY KEY); CREATE TABLE MANY (KEY INTEGER PRIMARY KEY); "
                + "INSERT INTO MANY WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 2001) SELECT i FROM n;";
            cmd.ExecuteNonQuery();
        }
        using var sp = Connected(dbPath);
        var log = new CapturedLog();
        using var loggers = Microsoft.Extensions.Logging.LoggerFactory.Create(logging => logging.AddProvider(log));
        var window = new ScheduleWindow(new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 7), ScheduleScale.Days, new DateTime(2026, 5, 2));
        async Task<string?> Problem(string rows, string alias = "direct-rooms", AppBlocksText? text = null)
        {
            var queries = Queries(sp, new GroupReportProvider(Source(rows), Source("STAYS"), allowedRole: "writers"),
                Microsoft.Extensions.Logging.LoggerFactoryExtensions.CreateLogger<ScheduleQueries>(loggers));
            var settings = Settings(alias, alias.Length == 0 ? "" : "direct-stays");
            return (text is null ? await queries.LoadAsync(settings, window, AppPageAccess.Anonymous, Guid.NewGuid(), Guid.NewGuid(), null, default)
                : await queries.LoadAsync(settings, window, AppPageAccess.Anonymous, Guid.NewGuid(), Guid.NewGuid(), null, text, default)).Problem;
        }

        Assert.Equal("The schedule's data is not available right now. Try again later or ask an administrator.", await Problem("NO_SUCH_TABLE"));
        Assert.Contains(log.Entries, entry => entry.Level == Microsoft.Extensions.Logging.LogLevel.Warning && entry.Message.Contains("could not read direct-rooms and direct-stays", StringComparison.Ordinal));
        Assert.Equal("This schedule has more data than it can show. Ask an administrator to narrow it.", await Problem("MANY"));
        Assert.Contains(log.Entries, entry => entry.Message.Contains("more than 2000 rows", StringComparison.Ordinal));
        Assert.Equal("This schedule has no rows source.", await Problem("STAYS", ""));

        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = new("fr-CA");
            AppBlocksText shipped = new([new ShippedTextSource(new([new(typeof(ScheduleQueries).Assembly)]))]);
            Assert.Equal("Les données de l’horaire ne sont pas disponibles pour l’instant. Réessayez plus tard ou contactez un administrateur.", await Problem("NO_SUCH_TABLE", text: shipped));
            Assert.Equal("Cet horaire n’a aucune source de rangées.", await Problem("STAYS", "", shipped));
        }
        finally { System.Globalization.CultureInfo.CurrentUICulture = previous; }
    }

    private static ServiceProvider Connected(string dbPath)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        services.AddTestConnections(registry => registry.AddConnection("App", _ => new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath};Pooling=False"), AurorisNet.AppBlocks.Connections.DatabaseDialect.Sqlite));
        return services.BuildServiceProvider();
    }

    private static ScheduleQueries Queries(IServiceProvider sp, IScheduleSourceProvider provider, Microsoft.Extensions.Logging.ILogger<ScheduleQueries> log)
    {
        var runtime = new AurorisNet.AppBlocks.DataSources.DataSourceRuntime(
            sp.GetRequiredService<AurorisNet.AppBlocks.Connections.IApplicationConnectionFactory>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<AurorisNet.AppBlocks.DataSources.DataSourceRuntime>.Instance);
        var umbracoCtx = TestStubs.Stub<Umbraco.Cms.Core.Web.IUmbracoContext>((_, _) => null);
        var umbracoAccessor = TestStubs.Stub<Umbraco.Cms.Core.Web.IUmbracoContextAccessor>((_, _) => null);
        var contexts = TestStubs.Stub<Umbraco.Cms.Core.Web.IUmbracoContextFactory>((_, _) =>
            new Umbraco.Cms.Core.UmbracoContextReference(umbracoCtx, true, umbracoAccessor));
        var warnings = new AurorisNet.AppBlocks.DataSources.PublishedDefinitionWarnings(
            Microsoft.Extensions.Logging.Abstractions.NullLogger<AurorisNet.AppBlocks.DataSources.PublishedDefinitionWarnings>.Instance);
        var users = new PrincipalUsers();
        var dataSources = new AurorisNet.AppBlocks.DataSources.DataSourceCatalog(contexts, null!, null!, runtime, users, [],
            Microsoft.Extensions.Logging.Abstractions.NullLogger<AurorisNet.AppBlocks.DataSources.DataSourceCatalog>.Instance);
        var publishedData = new AurorisNet.AppBlocks.DataSources.PublishedDataCatalog(contexts, null!, dataSources, runtime, warnings,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<AurorisNet.AppBlocks.DataSources.PublishedDataCatalog>.Instance);
        var dataQueries = new AurorisNet.AppBlocks.DataSources.DataSourceQueries(runtime, users, []);
        var scheduleSources = new ScheduleSources(publishedData, runtime, [provider]);
        return new ScheduleQueries(scheduleSources, dataQueries, log, Microsoft.Extensions.Options.Options.Create(new ScheduleOptions()));
    }

    private sealed class PrincipalUsers : AurorisNet.AppBlocks.DataSources.IDataSourceUserResolver
    {
        public Task<AurorisNet.AppBlocks.DataSources.DataSourceUser?> ResolveAsync(System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct) =>
            Task.FromResult<AurorisNet.AppBlocks.DataSources.DataSourceUser?>(principal.Identity?.IsAuthenticated == true
                ? new(principal.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value, null, "Reader", null, [], false) : null);
    }

    private sealed class GroupReportProvider(AurorisNet.AppBlocks.DataSources.DataSourceDefinition rows,
        AurorisNet.AppBlocks.DataSources.DataSourceDefinition bars, string allowedRole) : IScheduleSourceProvider
    {
        public bool TryResolve(string alias, out ScheduleSource? source)
        {
            source = alias switch {
                "direct-rooms" => new(alias, rows, FromReport: false),
                "direct-stays" => new(alias, bars, FromReport: false),
                "report-rooms" => new(alias, rows, FromReport: true),
                "report-stays" => new(alias, bars, FromReport: true),
                _ => null,
            };
            return source is not null;
        }
        public IReadOnlyList<string>? Columns(ScheduleSource source) => null;
        public ValueTask<bool> AuthorizeAsync(ScheduleSource source, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct = default) =>
            ValueTask.FromResult(!source.FromReport || user.Identity?.IsAuthenticated == true && user.IsInRole(allowedRole));
    }

    private static ServiceProvider Services()
    {
        var services = new ServiceCollection();
        services.AddScoped<IFormResource, SampleOrdersResource>();
        services.AddScoped<FormResourceRegistry>();
        services.AddScoped<IAppBlockPlugin, SchedulesBlockPlugin>();
        services.AddScoped<AppBlocksValidator>().AddShippedBlocks();
        return services.BuildServiceProvider();
    }
}
