using System.Security.Claims;
using AurorisNet.AppBlocks.Authentication;
using AurorisNet.AppBlocks.Databases;
using AurorisNet.AppBlocks.InteractiveReports.Tests;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Umbraco.Cms.Core.HealthChecks;
using Umbraco.Cms.Core.Sync;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>
/// The Application blocks health check's own lines, server role, data folder, and contributors with severities and actions, on a
/// container that has only what each line reads. Everything else the check reads is missing here and reports as an error line,
/// which also shows that a failed probe never makes the check throw.
/// </summary>
public sealed class AppBlocksHealthCheckTests
{
    [Theory]
    [InlineData(ServerRole.Subscriber)]
    [InlineData(ServerRole.SchedulingPublisher)]
    public async Task A_server_that_is_one_of_several_is_warned_that_load_balancing_is_not_supported(ServerRole role)
    {
        await using var site = Site(role);
        var status = Line(await site.Check.GetStatusAsync(), "Servers");
        Assert.Equal(StatusResultType.Warning, status.ResultType);
        Assert.Contains("does not support load-balanced sites", status.Message);
        Assert.Contains("App_Data/AppBlocks", status.Message);
        Assert.Contains("in-memory state", status.Message);
        Assert.Contains(role.ToString(), status.Message);
    }

    [Fact]
    public async Task A_single_server_is_ready_and_one_whose_role_is_not_known_yet_is_only_information()
    {
        await using (var single = Site(ServerRole.Single))
        {
            var status = Line(await single.Check.GetStatusAsync(), "Servers");
            Assert.Equal(StatusResultType.Success, status.ResultType);
            Assert.Equal("Servers: ready.", status.Message);
        }
        await using var unknown = Site(ServerRole.Unknown);
        Assert.Equal(StatusResultType.Info, Line(await unknown.Check.GetStatusAsync(), "Servers").ResultType);
    }

    [Fact]
    public async Task The_startup_log_warns_once_for_a_load_balanced_server_after_its_role_is_decided_and_never_for_a_single_one()
    {
        var role = new Role(ServerRole.Unknown);
        var logs = new RecordingLoggerProvider();
        var services = new ServiceCollection().AddLogging(logging => logging.AddProvider(logs)).AddSingleton<IServerRoleAccessor>(role).BuildServiceProvider();
        var warning = new ServerRoleStartupWarning(services, services.GetRequiredService<ILogger<ServerRoleStartupWarning>>())
            { Interval = TimeSpan.FromMilliseconds(20), Attempts = 500 };
        await warning.StartAsync(TestContext.Current.CancellationToken);
        // The service has looked more than once while the role was unknown, and has said nothing.
        for (var waited = 0; waited < 500 && role.Reads < 3; waited++) await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.True(role.Reads >= 3, "The role was not read again while it was unknown.");
        Assert.DoesNotContain(logs.Entries, entry => entry.Level == LogLevel.Warning);
        role.Current = ServerRole.Subscriber;
        await warning.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var entry = Assert.Single(logs.Entries, entry => entry.Level == LogLevel.Warning);
        Assert.Contains("does not support load-balanced sites", entry.Message);

        var quiet = new RecordingLoggerProvider();
        var single = new ServiceCollection().AddLogging(logging => logging.AddProvider(quiet)).AddSingleton<IServerRoleAccessor>(new Role(ServerRole.Single)).BuildServiceProvider();
        var none = new ServerRoleStartupWarning(single, single.GetRequiredService<ILogger<ServerRoleStartupWarning>>());
        await none.StartAsync(TestContext.Current.CancellationToken);
        await none.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.DoesNotContain(quiet.Entries, item => item.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task The_data_folder_is_an_error_naming_AppBlocks_DataRoot_when_it_does_not_exist_and_ready_when_writable()
    {
        await using (var writable = Site(ServerRole.Single))
        {
            Assert.Equal(StatusResultType.Success, Line(await writable.Check.GetStatusAsync(), "Data folder").ResultType);
            Assert.Empty(Directory.GetFiles(writable.Root, "*", SearchOption.AllDirectories));
        }
        await using var missing = Site(ServerRole.Single, dataRoot: Path.Combine(Path.GetTempPath(), "appblocks-missing-" + Guid.NewGuid().ToString("N")));
        var status = Line(await missing.Check.GetStatusAsync(), "Data folder");
        Assert.Equal(StatusResultType.Error, status.ResultType);
        Assert.Contains("AppBlocks:DataRoot", status.Message);
    }

    [Fact]
    public async Task A_reporter_shows_each_line_with_its_own_severity_and_actions_while_a_plain_contributor_still_shows_warnings()
    {
        var reporter = new Reporter([
            new(AppBlocksHealthSeverity.Information, "PDF output is not set up."),
            new(AppBlocksHealthSeverity.Warning, "A <public> form writes.", [new AppBlocksHealthAction("fix", "Fix it", "Fixes it.")]),
            new(AppBlocksHealthSeverity.Error, "Broken."),
        ]);
        await using var site = Site(ServerRole.Single, contributors: [reporter, new Plain(["One problem."]), new Reporter([])]);
        var statuses = (await site.Check.GetStatusAsync()).ToArray();

        var lines = statuses.Where(status => status.Message.StartsWith("Reporter: ", StringComparison.Ordinal)).ToArray();
        Assert.Equal([StatusResultType.Info, StatusResultType.Warning, StatusResultType.Error, StatusResultType.Success], lines.Select(line => line.ResultType));
        Assert.Equal("Reporter: A &lt;public&gt; form writes.", lines[1].Message);
        var action = Assert.Single(lines[1].Actions);
        Assert.Equal(AppBlocksHealthCheck.ActionAlias(reporter, "fix"), action.Alias);
        Assert.Equal(("Fix it", "Fixes it.", site.Check.Id), (action.Name, action.Description, action.HealthCheckId));
        Assert.Empty(lines[0].Actions ?? []);
        Assert.Equal("Reporter: ready.", lines[3].Message);

        var plain = Line(statuses, "Plain");
        Assert.Equal((StatusResultType.Warning, "Plain: One problem."), (plain.ResultType, plain.Message));

        // A reader that knows only problem strings sees the warnings and errors.
        Assert.Equal(["A <public> form writes.", "Broken."], await ((IAppBlocksHealthContributor)reporter).ProblemsAsync(default));
    }

    [Fact]
    public async Task A_reporter_that_throws_is_an_error_line_and_the_check_goes_on()
    {
        await using var site = Site(ServerRole.Single, contributors: [new Reporter(null), new Plain([])]);
        var statuses = (await site.Check.GetStatusAsync()).ToArray();
        Assert.Equal(StatusResultType.Error, Line(statuses, "Reporter").ResultType);
        Assert.Equal(StatusResultType.Success, Line(statuses, "Plain").ResultType);
    }

    [Fact]
    public async Task An_action_runs_only_for_an_AppBlocks_administrator_on_the_contributor_that_offered_it()
    {
        var reporter = new Reporter([]);
        var action = new HealthCheckAction(AppBlocksHealthCheck.ActionAlias(reporter, "fix"), Guid.Empty);

        await using (var editor = Site(ServerRole.Single, contributors: [reporter], administrator: false))
        {
            var refused = await editor.Check.ExecuteActionAsync(action);
            Assert.Equal(StatusResultType.Error, refused.ResultType);
            Assert.Contains("only an AppBlocks administrator", refused.Message);
            Assert.Empty(reporter.Executed);
        }
        await using (var anonymous = Site(ServerRole.Single, contributors: [reporter], administrator: null))
        {
            Assert.Equal(StatusResultType.Error, (await anonymous.Check.ExecuteActionAsync(action)).ResultType);
            Assert.Empty(reporter.Executed);
        }

        await using var admin = Site(ServerRole.Single, contributors: [reporter], administrator: true);
        var done = await admin.Check.ExecuteActionAsync(action);
        Assert.Equal((StatusResultType.Success, "Reporter: Did fix."), (done.ResultType, done.Message));
        Assert.Equal(["fix"], reporter.Executed);
        Assert.Equal(StatusResultType.Success, admin.Check.ExecuteAction(action).ResultType);

        // An alias no contributor owns, and a contributor whose action fails, are statuses too.
        Assert.Equal(StatusResultType.Error, (await admin.Check.ExecuteActionAsync(new HealthCheckAction("Nobody/fix", Guid.Empty))).ResultType);
        Assert.Equal(StatusResultType.Error, (await admin.Check.ExecuteActionAsync(new HealthCheckAction("no-separator", Guid.Empty))).ResultType);
        var failing = await admin.Check.ExecuteActionAsync(new HealthCheckAction(AppBlocksHealthCheck.ActionAlias(reporter, "throw"), Guid.Empty));
        Assert.Equal(StatusResultType.Error, failing.ResultType);
    }

    [Fact]
    public async Task A_contributor_that_offers_no_actions_answers_one_with_an_error()
    {
        var line = await ((IAppBlocksHealthReporter)new Quiet()).ExecuteActionAsync("anything", default);
        Assert.Equal(AppBlocksHealthSeverity.Error, line.Severity);
    }

    private static HealthCheckStatus Line(IEnumerable<HealthCheckStatus> statuses, string label)
        => Assert.Single(statuses, status => status.Message.StartsWith(label + ":", StringComparison.Ordinal));

    private static Fixture Site(ServerRole role, string? dataRoot = null, IAppBlocksHealthContributor[]? contributors = null, bool? administrator = true)
    {
        var root = SiteDiagnostics.CreateTempSubdirectory("appblocks-health-").FullName;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["AppBlocks:DataRoot"] = dataRoot ?? root }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<IWebHostEnvironment>(new Environment(root));
        services.AddSingleton<IServerRoleAccessor>(new Role(role));
        foreach (var contributor in contributors ?? []) services.AddScoped(_ => contributor);
        services.AddAuthorizationCore(options => options.AddPolicy(AppBlocksAuthorization.AdministratorPolicy, policy => policy.RequireClaim("administrator")));
        if (administrator is { } isAdministrator)
        {
            var user = new ClaimsPrincipal(new ClaimsIdentity(isAdministrator ? [new Claim("administrator", "yes")] : [], "Test"));
            services.AddSingleton<Microsoft.AspNetCore.Http.IHttpContextAccessor>(new Microsoft.AspNetCore.Http.HttpContextAccessor {
                HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext { User = user },
            });
        }
        var provider = services.BuildServiceProvider();
        return new(provider, new AppBlocksHealthCheck(provider.GetRequiredService<IServiceScopeFactory>()), root);
    }

    private sealed record Fixture(ServiceProvider Provider, AppBlocksHealthCheck Check, string Root) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Provider.DisposeAsync();
            try { Directory.Delete(Root, recursive: true); } catch (IOException) { }
        }
    }

    private sealed class Role(ServerRole role) : IServerRoleAccessor
    {
        private int reads;
        public ServerRole Current { get; set; } = role;
        /// <summary>How many times the role has been asked for.</summary>
        public int Reads => Volatile.Read(ref reads);
        public ServerRole CurrentServerRole { get { Interlocked.Increment(ref reads); return Current; } }
    }

    /// <summary>Reports the given lines, or throws when given none at all.</summary>
    private sealed class Reporter(IReadOnlyList<AppBlocksHealthLine>? lines) : IAppBlocksHealthReporter
    {
        public List<string> Executed { get; } = [];
        public string Label => "Reporter";
        public Task<IReadOnlyList<AppBlocksHealthLine>> ReportAsync(CancellationToken ct)
            => lines is null ? throw new InvalidOperationException("The probe failed.") : Task.FromResult(lines);
        public Task<AppBlocksHealthLine> ExecuteActionAsync(string alias, CancellationToken ct)
        {
            if (alias == "throw") throw new InvalidOperationException("The action failed.");
            Executed.Add(alias);
            return Task.FromResult(new AppBlocksHealthLine(AppBlocksHealthSeverity.Information, $"Did {alias}."));
        }
    }

    private sealed class Quiet : IAppBlocksHealthReporter
    {
        public string Label => "Quiet";
        public Task<IReadOnlyList<AppBlocksHealthLine>> ReportAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<AppBlocksHealthLine>>([]);
    }

    private sealed class Plain(IEnumerable<string> problems) : IAppBlocksHealthContributor
    {
        public string Label => "Plain";
        public Task<IEnumerable<string>> ProblemsAsync(CancellationToken ct) => Task.FromResult(problems);
    }

    private sealed class Environment(string root) : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "AppBlocks.Tests";
        public string EnvironmentName { get; set; } = "Development";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = root;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }
}
