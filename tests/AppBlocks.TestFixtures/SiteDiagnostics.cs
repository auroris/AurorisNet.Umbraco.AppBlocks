using Microsoft.AspNetCore.Builder;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Logging;
using Umbraco.Cms.Core.Sync;
using Umbraco.Cms.Infrastructure.HostedServices;

namespace AurorisNet.AppBlocks.Testing;

public static class SiteDiagnostics
{
    private static readonly Lazy<string> Run = new(CreateRun);
    private static readonly Lazy<bool> Sweep = new(() => {
        if (LocalDbInstalled()) CleanOldLocalDbObjects();
        return true;
    });
    public static void SweepLocalDb() => _ = Sweep.Value;
    private static FileStream? lease;

    public static DirectoryInfo CreateTempSubdirectory(string prefix)
        => Directory.CreateDirectory(Path.Combine(Run.Value, prefix + Guid.NewGuid().ToString("N")));

    private static string CreateRun()
    {
        var parent = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "AppBlocks.TestRuns"));
        var current = new DirectoryInfo(Path.Combine(parent.FullName, Guid.NewGuid().ToString("N")));
        // Keep the lease outside the tree. A partial recursive deletion must leave the run reclaimable.
        var leasePath = current.FullName + ".lock";
        lease = new FileStream(leasePath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        current.Create();
        foreach (var old in parent.EnumerateDirectories())
        {
            if (old.Name == current.Name || !Guid.TryParseExact(old.Name, "N", out _) || old.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            try
            {
                var oldLease = old.FullName + ".lock";
                using (new FileStream(oldLease, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose))
                {
                    old.Delete(recursive: true);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        AppDomain.CurrentDomain.ProcessExit += (_, _) => {
            try { Delete(current.FullName); }
            finally { lease.Dispose(); }
        };
        return current.FullName;
    }

    public static bool LocalDbInstalled()
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var versions = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Microsoft SQL Server Local DB\Installed Versions");
        return versions?.GetSubKeyNames().Length > 0;
    }

    // A killed test process cannot dispose its LocalDB fixtures. Only reclaim exact generated names on this user's instance.
    private static void CleanOldLocalDbObjects()
    {
        try
        {
            using var connection = new SqlConnection(@"Server=(localdb)\MSSQLLocalDB;Database=master;Integrated Security=true;Connect Timeout=5;TrustServerCertificate=true;Pooling=false");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT 'DATABASE', name FROM sys.databases AS db
                WHERE create_date < DATEADD(day, -1, GETDATE())
                  AND owner_sid = SUSER_SID()
                  AND (name LIKE 'setup[_]test[_]%' OR name LIKE 'AppBlocksTest[_]%'
                       OR name LIKE 'att[_]test[_]%' OR name LIKE 'ds[_]test[_]%' OR name LIKE 'ds[_]regression[_]%')
                  AND NOT EXISTS (SELECT 1 FROM sys.dm_exec_sessions WHERE database_id = db.database_id)
                UNION ALL
                SELECT 'LOGIN', name FROM sys.sql_logins AS login
                WHERE create_date < DATEADD(day, -1, GETDATE()) AND name LIKE 'setup[_]low[_]%'
                  AND NOT EXISTS (SELECT 1 FROM sys.dm_exec_sessions WHERE security_id = login.sid)
                ORDER BY 1, 2
                """;
            var drops = new List<string>();
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    var kind = reader.GetString(0);
                    var name = reader.GetString(1);
                    if (kind == "DATABASE" && (GeneratedName(name, "setup_test_", 12) || GeneratedName(name, "AppBlocksTest_", 32)
                        || GeneratedName(name, "att_test_", 12) || GeneratedName(name, "ds_test_", 12) || GeneratedName(name, "ds_regression_", 12)))
                        drops.Add($"DROP DATABASE IF EXISTS [{name}]");
                    if (kind == "LOGIN" && GeneratedName(name, "setup_low_", 12))
                    {
                        var database = "setup_test_" + name["setup_low_".Length..];
                        drops.Add($"IF DB_ID('{database}') IS NULL AND SUSER_ID('{name}') IS NOT NULL DROP LOGIN [{name}]");
                    }
                }
            }
            foreach (var drop in drops)
            {
                command.CommandText = drop;
                try { command.ExecuteNonQuery(); }
                catch (SqlException error) { Console.Error.WriteLine($"LocalDB cleanup deferred for {drop}: {error.Message}"); }
            }
        }
        catch (SqlException error) { Console.Error.WriteLine($"LocalDB cleanup deferred: {error.Message}"); }

        static bool GeneratedName(string name, string prefix, int digits) => name.Length == prefix.Length + digits
            && name.StartsWith(prefix, StringComparison.Ordinal) && name.AsSpan(prefix.Length).IndexOfAnyExcept("0123456789abcdef") < 0;
    }

    /// <summary>
    /// The connection string of a test site's Umbraco database. It pools connections, as Umbraco's own does: opening and closing the file
    /// for each query made the sites noticeably slower. <see cref="Delete"/> closes them. The unattended install needs the file to exist.
    /// </summary>
    public static string UmbracoDatabase(string root)
    {
        var path = Path.Combine(root, "umbraco.db");
        using (File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite)) { }
        return new SqliteConnectionStringBuilder { DataSource = path, Pooling = true }.ToString();
    }

    /// <summary>
    /// Holds back Umbraco's own background work, so that nothing but the test uses the site's SQLite database. A single server writes no
    /// server registration, which Umbraco otherwise does 15 seconds after the start. The queue indexes each saved page for search, which
    /// no test uses, and its reads met the next save: each time one of them waited 150 milliseconds, for half of a site's start.
    /// </summary>
    private static void HoldBackgroundWork(IServiceCollection services)
    {
        services.Replace(ServiceDescriptor.Singleton<IServerRoleAccessor, SingleServerRoleAccessor>());
        services.Remove(services.Single(service => service.ImplementationType == typeof(QueuedHostedService)));
    }

    public static void Configure(WebApplicationBuilder builder, ILoggerProvider? recording = null)
    {
        HoldBackgroundWork(builder.Services);
        var root = builder.Environment.ContentRootPath;
        var output = TestContext.Current.TestOutputHelper;
        output?.WriteLine($"Umbraco test site: {root}");
        builder.Services.AddSerilog((_, log) => {
            log.MinimumLevel.Is(recording is null ? LogEventLevel.Information : LogEventLevel.Verbose)
                .WriteTo.File(Path.Combine(root, "umbraco", "Logs", "test-site.log"), restrictedToMinimumLevel: LogEventLevel.Information, shared: true)
                .WriteTo.Sink(new ErrorSink(output), LogEventLevel.Error);
            if (recording is null) return;
            var providers = new LoggerProviderCollection();
            providers.AddProvider(recording);
            log.WriteTo.Providers(providers);
        }, preserveStaticLogger: true);
    }

    private sealed class ErrorSink(ITestOutputHelper? output) : ILogEventSink
    {
        public void Emit(LogEvent message) => WriteDiagnostic(output, message.RenderMessage() + Environment.NewLine + message.Exception);
    }

    private static void WriteDiagnostic(ITestOutputHelper? output, string message)
    {
        if ((TestContext.Current.TestOutputHelper ?? output) is { } target)
        {
            try { target.WriteLine(message); return; }
            catch (InvalidOperationException) { } // A background request can finish after the test ends.
        }
        Console.Error.WriteLine(message);
    }

    public static HttpClient CreateClient(Uri address, HttpMessageHandler? inner = null, TimeSpan? timeout = null)
        => new(new ResponseDiagnostics(inner ?? new HttpClientHandler(), TestContext.Current.TestOutputHelper)) { BaseAddress = address, Timeout = timeout ?? TimeSpan.FromSeconds(100) };

    private sealed class ResponseDiagnostics(HttpMessageHandler inner, ITestOutputHelper? output) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = await base.SendAsync(request, ct);
            if ((int)response.StatusCode >= 500)
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                WriteDiagnostic(output, $"{request.Method} {request.RequestUri?.AbsolutePath}: {(int)response.StatusCode} {body[..Math.Min(1500, body.Length)]}");
            }
            return response;
        }
    }

    public static void Delete(string path)
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(path, recursive: true); }
        catch (DirectoryNotFoundException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Test site cleanup deferred for {path}: {error.Message}");
        }
    }
}
