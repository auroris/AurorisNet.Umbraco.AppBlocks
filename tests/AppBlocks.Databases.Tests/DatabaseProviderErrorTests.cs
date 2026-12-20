using AurorisNet.AppBlocks.Databases;

namespace AurorisNet.AppBlocks.Tests;

public sealed class DatabaseProviderErrorTests
{
    private const string Rejected = "The provider rejected the connection settings.";

    [Theory]
    [InlineData("Login failed. Username=alice")]
    [InlineData("SSL failed, SslPassword=hunter2")]
    [InlineData("Could not read Passfile=/home/alice/.pgpass")]
    [InlineData("Proxy authentication failed: Proxy Password=hunter2")]
    [InlineData("Proxy User Id=alice rejected")]
    [InlineData("Cannot connect to postgres://alice:hunter2@db.example.test:5432/app")]
    [InlineData("Cannot connect to jdbc:oracle://alice:hunter2@db.example.test/app")]
    public void Credentials_in_provider_text_are_not_shown(string message)
        => Assert.Equal(Rejected, DatabaseProviderError.Describe(new InvalidOperationException(message)));

    [Theory]
    [InlineData("Username")]
    [InlineData("SslPassword")]
    [InlineData("Passfile")]
    [InlineData("Proxy Password")]
    public void The_values_of_the_new_keys_are_replaced_in_the_error(string key)
    {
        var detail = DatabaseProviderError.Describe(new InvalidOperationException("Failed for sentinel-value on host db1"), $"Host=db1;{key}=sentinel-value");
        Assert.DoesNotContain("sentinel-value", detail);
    }

    [Fact]
    public void Text_without_credentials_is_left_unchanged()
    {
        const string message = "Connection to https://db.example.test:5432/app timed out after 30 seconds. See user documentation at http://example.test/help.";
        Assert.Equal(message, DatabaseProviderError.Describe(new InvalidOperationException(message)));
    }

    [Fact]
    public void Database_diagnostics_preserve_provider_context_and_remove_connection_credentials()
    {
        var unknown = Assert.Throws<InvalidOperationException>(() => Connections.DatabaseKinds.FromProvider("old-provider"));
        Assert.Contains("old-provider", unknown.Message);
        const string connection = "Server=example;User ID=editor;Password=\"part;two\"";
        var error = new InvalidOperationException($"Login failed for editor using {connection} (part;two).");
        var detail = DatabaseProviderError.Describe(error, connection);
        Assert.Contains("Login failed", detail);
        Assert.DoesNotContain("editor", detail);
        Assert.DoesNotContain("part;two", detail);
        Assert.DoesNotContain("Server=", detail);
        Assert.DoesNotContain("secret", DatabaseProviderError.Describe(new InvalidOperationException("Invalid Pwd=secret")));
    }

    [Fact]
    public void A_connection_string_the_provider_cannot_parse_gets_the_plain_refusal()
        => Assert.Equal(Rejected, DatabaseProviderError.Describe(new InvalidOperationException("Format of the initialization string does not conform to specification."), "not a connection string"));
}
