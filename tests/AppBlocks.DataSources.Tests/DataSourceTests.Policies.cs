using System.Data;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;

namespace AurorisNet.AppBlocks.Tests;

public sealed partial class DataSourceTests
{
    [Fact]
    public async Task Concurrent_lookups_build_a_plan_once_and_rebuild_an_expired_one_once_while_it_serves()
    {
        var clock = new MovableTime(Now);
        var factory = new CountingConnections($"Data Source={file};Pooling=False") { Delay = TimeSpan.FromMilliseconds(500) };
        var counted = new DataSourceRuntime(factory, services.GetRequiredService<Microsoft.Extensions.Logging.ILogger<DataSourceRuntime>>(), clock);
        var definition = Definition(Tasks());
        Task<DataSourceRuntime.PlanEntry[]> Many() => Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => counted.Plan(definition))));
        // Twenty requests for a definition with no plan yet wait for one build and share it.
        var first = await Many();
        Assert.Equal(1, factory.Created);
        Assert.NotNull(first[0].Plan);
        Assert.All(first, entry => Assert.Same(first[0], entry));
        // Past its minute the plan keeps serving, at once, while one rebuild reads the schema in the background.
        clock.Now += TimeSpan.FromMinutes(2);
        Assert.All(await Many(), entry => Assert.Same(first[0], entry));
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (ReferenceEquals(counted.Plan(definition), first[0]) && waited.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(20);
        var rebuilt = counted.Plan(definition);
        Assert.NotSame(first[0], rebuilt);
        Assert.True(rebuilt.Expires > clock.GetUtcNow());
        Assert.Equal(2, factory.Created);
    }

    private sealed class MovableTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    /// <summary>SQLite connections that count how many a caller made, each after a delay, so concurrent callers overlap.</summary>
    private sealed class CountingConnections(string connectionString) : AurorisNet.AppBlocks.Connections.IApplicationConnectionFactory
    {
        private int created;
        public int Created => Volatile.Read(ref created);
        public TimeSpan Delay { get; init; }
        public System.Data.Common.DbConnection CreateConnection(string name)
        {
            Interlocked.Increment(ref created);
            Thread.Sleep(Delay);
            return new SqliteConnection(connectionString);
        }
        public AurorisNet.AppBlocks.Connections.DatabaseDialect Dialect(string name) => AurorisNet.AppBlocks.Connections.DatabaseDialect.Sqlite;
        public void SetDetectedDialect(string name, AurorisNet.AppBlocks.Connections.DatabaseDialect dialect) { }
    }

    [Theory]
    [InlineData("members", true, false, false)]
    [InlineData("users", false, true, true)]
    [InlineData("administrators", false, false, true)]
    public async Task Application_policy_chooses_members_users_or_a_user_group(string rule, bool memberAllowed, bool editorAllowed, bool adminAllowed)
    {
        var policy = new Policy(request => rule switch {
            "members" => request.User.IsMember,
            "users" => request.User.IsBackOfficeUser,
            _ => request.User.IsInUserGroup("admin"),
        });
        var source = Working(Tasks(), policy);
        foreach (var (account, allowed) in new[] { (Owner, memberAllowed), (Editor, editorAllowed), (Administrator, adminAllowed) }) {
            Assert.Equal(allowed ? 200 : 403, (await source.LoadAsync("1", Context(account), default)).Status);
            var queries = new DataSourceQueries(runtime, new TestUsers(), [policy]);
            if (allowed) Assert.NotEmpty((await queries.QueryAsync(Definition(Tasks()), Context(account))).Rows);
            else await Assert.ThrowsAsync<UnauthorizedAccessException>(() => queries.QueryAsync(Definition(Tasks()), Context(account)));
        }
    }

    [Fact]
    public async Task Application_values_are_resolved_once_per_request_for_every_operation_and_row()
    {
        var provider = new CountingProvider("editor");
        var providers = new BindVariableProviders([provider]);
        var source = new SqlDataSource(Definition(Tasks(("insertDefaults", "OWNER_SID = :APP.owner"))), runtime, new TestUsers(), [], providers);
        var context = Context(Editor) with { SubmissionKey = Guid.NewGuid().ToString() };
        var created = await source.CreateAsync(Json(new { title = "From a provider", projectId = "1" }), context, default);
        Assert.Equal(200, created.Status);
        Assert.Equal(1, provider.Calls);
        Assert.Equal("editor", Scalar($"SELECT OWNER_SID FROM TASKS WHERE TASK_ID = {created.Record!.Key}"));
        // Three rows in one save, in the same request, take the same answer, so a time- or database-dependent one cannot differ between them.
        var batch = await source.SaveRowsAsync(new DataSourceScope("projectId", "1"), [
            new(RowOperation.Create, null, null, Json(new { title = "First of three" })), new(RowOperation.Create, null, null, Json(new { title = "Second" })),
            new(RowOperation.Update, created.Record.Key, created.Record.Checksum, Json(new { title = "Third, changed" }))],
            context with { SubmissionKey = Guid.NewGuid().ToString() }, 100, default);
        Assert.Equal(200, batch.Status);
        Assert.Equal(1, provider.Calls);
        // Other parameters, another form or another request ask again.
        await providers.ResolveAsync(context with { Parameters = new Dictionary<string, string> { ["tag"] = "Crew" } }, default);
        Assert.Equal(2, provider.Calls);
        await providers.ResolveAsync(context with { FormKey = Guid.NewGuid() }, default);
        Assert.Equal(3, provider.Calls);
        await new BindVariableProviders([provider]).ResolveAsync(context, default);
        Assert.Equal(4, provider.Calls);
    }

    [Fact]
    public async Task A_form_update_reads_the_signed_in_account_once()
    {
        // The request's resolver over Umbraco's member store, counting how often the store is read.
        var reads = 0;
        var member = new Umbraco.Cms.Core.Security.MemberIdentityUser { Key = Guid.NewGuid(), IsApproved = true, UserName = Owner.Name, Email = Owner.Email };
        Task<Umbraco.Cms.Core.Security.MemberIdentityUser?> Read() { reads++; return Task.FromResult<Umbraco.Cms.Core.Security.MemberIdentityUser?>(member); }
        var members = ServiceStub.Of<Umbraco.Cms.Core.Security.IMemberManager>((method, _) => method.Name switch {
            "FindByIdAsync" => Read(), "GetRolesAsync" => Task.FromResult<IList<string>>(["Planners"]), _ => throw new NotImplementedException(method.Name),
        });
        var logins = ServiceStub.Of<Umbraco.Cms.Core.Services.IExternalLoginWithKeyService>((method, _) => Array.CreateInstance(method.ReturnType.GenericTypeArguments[0], 0));
        var nobody = ServiceStub.Of<Umbraco.Cms.Core.Services.IUserService>((method, _) => throw new NotImplementedException(method.Name));
        var users = new UmbracoDataSourceUsers(members, new AurorisNet.AppBlocks.Authentication.ApplicationAccessPolicy(nobody), logins);
        var policy = new Policy(_ => true);
        var source = new SqlDataSource(Definition(Tasks()), runtime, users, [policy]);
        var context = Context(Owner);
        // The form endpoint loads the record before it saves the change; the policy is asked on both, and each one sees the account.
        var loaded = await source.LoadAsync("1", context, default);
        var updated = await source.UpdateAsync("1", Json(new { title = "Paint the hangar again" }), loaded.Record!.Checksum, context, default);
        Assert.Equal(200, updated.Status);
        Assert.All(policy.Requests, request => Assert.True(request.User.IsInMemberGroup("Planners")));
        Assert.Equal(1, reads);
    }

    public class ServiceStub : System.Reflection.DispatchProxy
    {
        private Func<System.Reflection.MethodInfo, object?[]?, object?> call = null!;
        public static T Of<T>(Func<System.Reflection.MethodInfo, object?[]?, object?> call) where T : class
        {
            var proxy = Create<T, ServiceStub>();
            ((ServiceStub)(object)proxy).call = call;
            return proxy;
        }
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args) => call(method!, args);
    }

    private sealed class CountingProvider(string owner) : IBindVariableProvider
    {
        public int Calls { get; private set; }
        public ValueTask<IReadOnlyDictionary<string, object?>?> ResolveAsync(FormExecutionContext context, CancellationToken ct)
        {
            Calls++;
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>?>(new Dictionary<string, object?> { ["owner"] = owner });
        }
    }

    private sealed class Policy(Func<DataSourceRequest, bool> allow) : IDataSourcePolicy
    {
        public List<DataSourceRequest> Requests { get; } = [];
        public ValueTask<bool> IsAllowedAsync(DataSourceRequest request, CancellationToken ct) { Requests.Add(request); return ValueTask.FromResult(allow(request)); }
    }

    private sealed class ScopedRefusal(Func<DataSourceRequest, bool> applies) : IScopedDataSourcePolicy
    {
        public int Asked { get; private set; }
        public bool Applies(DataSourceRequest request) => applies(request);
        public ValueTask<bool> IsAllowedAsync(DataSourceRequest request, CancellationToken ct) { Asked++; return ValueTask.FromResult(false); }
    }

    /// <summary>A registered policy that refuses everything it is asked; only its scope decides where.</summary>
    private sealed class RefuseAll : IDataSourcePolicy
    {
        public ValueTask<bool> IsAllowedAsync(DataSourceRequest request, CancellationToken ct) => ValueTask.FromResult(false);
    }

    [Fact]
    public async Task A_scoped_policy_is_skipped_outside_its_scope_and_decides_inside_it()
    {
        var elsewhere = new ScopedRefusal(request => request.DataSource.StartsWith("bbs.", StringComparison.Ordinal));
        Assert.Equal(200, (await Working(Tasks(), elsewhere).LoadAsync("1", Context(Owner), default)).Status);
        Assert.Equal(0, elsewhere.Asked);
        var here = new ScopedRefusal(request => request.DataSource == "tasks");
        Assert.Equal(403, (await Working(Tasks(), here).LoadAsync("1", Context(Owner), default)).Status);
        Assert.True(here.Asked > 0);
        // An unscoped policy keeps deciding everything, beside a scoped one that is skipped.
        Assert.Equal(403, (await Working(Tasks(), elsewhere, new Policy(_ => false)).LoadAsync("1", Context(Owner), default)).Status);
        var queries = new DataSourceQueries(runtime, new TestUsers(), [elsewhere]);
        Assert.Equal(3, (await queries.QueryAsync(Definition(Tasks()), Context(Owner), ct: default)).Rows.Count);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new DataSourceQueries(runtime, new TestUsers(), [here]).QueryAsync(Definition(Tasks()), Context(Owner), ct: default));
    }

    [Fact]
    public async Task A_policy_registered_with_a_scope_governs_only_matching_aliases_and_pages()
    {
        var page = Guid.NewGuid();
        IDataSourcePolicy Registered(DataSourcePolicyScope scope)
        {
            var collection = new ServiceCollection();
            collection.AddDataSourcePolicy<RefuseAll>(scope);
            return collection.BuildServiceProvider().CreateScope().ServiceProvider.GetServices<IDataSourcePolicy>().Single();
        }
        var onPage = Context(Owner) with { PageKey = page };
        async Task<int> Load(IDataSourcePolicy policy, FormExecutionContext context) => (await Working(Tasks(), policy).LoadAsync("1", context, default)).Status;
        Assert.Equal(200, await Load(Registered(new("bbs.")), onPage));
        Assert.Equal(403, await Load(Registered(new("TASK")), onPage)); // The prefix ignores case, so a near miss is governed rather than skipped.
        Assert.Equal(403, await Load(Registered(new()), onPage));
        Assert.Equal(403, await Load(Registered(new("tasks", [page])), onPage));
        Assert.Equal(200, await Load(Registered(new("tasks", [page])), Context(Owner)));
        Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddDataSourcePolicy<RefuseAll>(null!));
    }

    [Fact]
    public async Task Policies_receive_edit_permission_for_the_host_page_on_reads_writes_and_row_batches()
    {
        var pageKey = Guid.NewGuid();
        var context = Context(Editor) with { PageKey = pageKey };
        var users = new PageUsers(pageKey);
        var policy = new Policy(request => request.User.CanEditPage);
        var definition = Definition(Tasks(("insertDefaults", "OWNER_SID = 'editor'")));
        var source = new SqlDataSource(definition, runtime, users, [policy]);
        var queries = new DataSourceQueries(runtime, users, [policy]);
        Assert.Equal(200, (await source.InitializeAsync(context, default)).Status);
        var created = await source.CreateAsync(Json(new { title = "Page editor", projectId = "1" }), context, default);
        Assert.Equal(200, created.Status);
        var key = created.Record!.Key!;
        Assert.Equal(200, (await source.LoadAsync(key, context, default)).Status);
        var updated = await source.UpdateAsync(key, Json(new { title = "Updated" }), created.Record.Checksum, context, default);
        Assert.Equal(200, updated.Status);
        Assert.NotEmpty((await queries.QueryAsync(definition, context)).Rows);
        var scope = new DataSourceScope("projectId", "1");
        Assert.Equal(200, (await source.ListRowsAsync(scope, context, 100, default)).Status);
        Assert.Equal(200, (await source.SaveRowsAsync(scope, [new(RowOperation.Update, key, updated.Record!.Checksum, Json(new { title = "Batch updated" }))],
            context with { SubmissionKey = Guid.NewGuid().ToString() }, 100, default)).Status);
        var saved = await source.LoadAsync(key, context, default);
        Assert.Equal(204, (await source.DeleteAsync(key, saved.Record!.Checksum, context, default)).Status);
        Assert.All(policy.Requests, request => {
            Assert.Equal(pageKey, request.Context.PageKey);
            Assert.True(request.User.CanEditPage);
        });
        Assert.All(Enum.GetValues<DataSourceAction>(), action => Assert.Contains(policy.Requests, request => request.Action == action));

        // The same account on another page gets refused by the rule; no permission leaks between pages.
        var otherPage = context with { PageKey = Guid.NewGuid() };
        var original = (await source.LoadAsync("1", context, default)).Record!;
        Assert.Equal(403, (await source.InitializeAsync(otherPage, default)).Status);
        Assert.Equal(403, (await source.LoadAsync("1", otherPage, default)).Status);
        Assert.Equal(403, (await source.CreateAsync(Json(new { title = "Refused" }), otherPage with { SubmissionKey = Guid.NewGuid().ToString() }, default)).Status);
        Assert.Equal(403, (await source.UpdateAsync("1", Json(new { title = "Refused" }), original.Checksum, otherPage, default)).Status);
        Assert.Equal(403, (await source.DeleteAsync("1", original.Checksum, otherPage, default)).Status);
        Assert.Equal(403, (await source.ListRowsAsync(scope, otherPage, 100, default)).Status);
        Assert.Equal(403, (await source.SaveRowsAsync(scope, [new(RowOperation.Update, "1", original.Checksum, Json(new { title = "Refused" }))], otherPage, 100, default)).Status);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => queries.QueryAsync(definition, otherPage));
        Assert.Equal("Paint the hangar", Scalar("SELECT TITLE FROM TASKS WHERE TASK_ID = 1"));
    }

    private sealed class PageUsers(Guid editablePage) : IDataSourceUserResolver
    {
        public Task<DataSourceUser?> ResolveAsync(ClaimsPrincipal principal, CancellationToken ct) => throw new InvalidOperationException("The calling page is required.");
        public Task<DataSourceUser?> ResolveAsync(FormExecutionContext context, CancellationToken ct)
            => Task.FromResult<DataSourceUser?>(Editor with { CanEditPage = context.PageKey == editablePage });
    }

    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);

    private void Execute(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={file};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private object? Scalar(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={file};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = command.ExecuteScalar();
        return value is DBNull ? null : value;
    }

    private long Count(string where = "1 = 1") => (long)Scalar("SELECT COUNT(*) FROM TASKS WHERE " + where)!;
}
