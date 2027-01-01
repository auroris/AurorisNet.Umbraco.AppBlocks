using System.Data.Common;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.SqlWorkspace;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>One database, and the plugin's own services over it.</summary>
internal sealed class SqlBench(DatabaseDialect kind, Func<DbConnection> create) : IApplicationConnectionFactory
{
    private static readonly DataSourceUser Editor = new("backoffice:1", null, "jsmith", "jsmith@example.invalid", ["Editors", "Planners"], IsBackOfficeUser: true);

    public DatabaseDialect Kind => kind;
    public SqlRuns Runs { get; } = new();
    public DbConnection CreateConnection(string name) => create();
    public DatabaseDialect Dialect(string name) => kind;
    public void SetDetectedDialect(string name, DatabaseDialect detected) { }

    public SqlCatalog Catalog => new(this);

    public Task<SqlRunResult> RunAsync(SqlRunRequest request)
        => new SqlRunner(this, new ConnectionCatalog(new ConfigurationBuilder().Build(), new Host(), new EphemeralDataProtectionProvider()), Runs)
            .RunAsync(request, Editor, TestContext.Current.CancellationToken);

    public Task<SqlRunResult> RunAsync(string sql, int rows = 500, Dictionary<string, string?>? samples = null, bool trial = false, bool confirmed = false)
        => RunAsync(new(Guid.NewGuid(), "Test", sql, 0, sql.Length, samples, rows, Trial: trial, Confirmed: confirmed));

    public async Task<string?> ValueAsync(string sql)
    {
        var result = await RunAsync(sql);
        Assert.Null(result.Error);
        Assert.Null(result.Outcomes[0].Error);
        return result.Outcomes[0].Results[0].Rows[0][0];
    }

    private sealed class Host : IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = "";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ApplicationName { get; set; } = "Tests";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public string EnvironmentName { get; set; } = "Development";
    }
}
