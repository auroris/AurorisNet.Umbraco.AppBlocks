using Microsoft.AspNetCore.Builder;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace AurorisNet.AppBlocks.Testing;

internal static class SiteDiagnostics
{
    private static readonly Lazy<string> Run = new(CreateRun);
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
                    // Older runs kept their lease inside the tree and could lose it during a partial cleanup.
                    var previousLease = Path.Combine(old.FullName, "run.lock");
                    if (File.Exists(previousLease)) File.Open(previousLease, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose();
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

    public static void Configure(WebApplicationBuilder builder)
    {
        var root = builder.Environment.ContentRootPath;
        var output = TestContext.Current.TestOutputHelper;
        output?.WriteLine($"Umbraco test site: {root}");
        builder.Services.AddSerilog((_, log) => log.MinimumLevel.Information()
            .WriteTo.File(Path.Combine(root, "umbraco", "Logs", "test-site.log"), shared: true)
            .WriteTo.Sink(new ErrorSink(output), LogEventLevel.Error), preserveStaticLogger: true);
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
        try { Directory.Delete(path, recursive: true); }
        catch (DirectoryNotFoundException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Test site cleanup deferred for {path}: {error.Message}");
        }
    }
}
