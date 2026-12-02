using Microsoft.Data.SqlClient;

namespace AurorisNet.AppBlocks.Testing;

/// <summary>A new, uniquely named SQL Server test database. Disposal drops the database this instance created.</summary>
public sealed class TemporarySqlServerDatabase : IDisposable
{
    private readonly string master;
    private bool disposed;
    public string Name { get; }
    public string ConnectionString { get; }

    /// <param name="serverConnectionString">Connection string for a test SQL Server whose account may create and drop databases.</param>
    public TemporarySqlServerDatabase(string serverConnectionString)
    {
        Name = "AppBlocksTest_" + Guid.NewGuid().ToString("N");
        master = new SqlConnectionStringBuilder(serverConnectionString) { InitialCatalog = "master", Pooling = false }.ToString();
        ConnectionString = new SqlConnectionStringBuilder(serverConnectionString) { InitialCatalog = Name, Pooling = false }.ToString();
        Execute(master, $"CREATE DATABASE [{Name}]");
    }

    public void Dispose()
    {
        if (disposed) return;
        Execute(master, $"ALTER DATABASE [{Name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{Name}]");
        disposed = true;
    }

    private static void Execute(string connectionString, string sql)
    {
        using var connection = new SqlConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 90;
        command.ExecuteNonQuery();
    }
}
