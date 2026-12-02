using AurorisNet.AppBlocks.Databases;
using AurorisNet.AppBlocks.Setup;
using Microsoft.Data.Sqlite;

namespace AurorisNet.AppBlocks.Tests;

public class MemberAccountKeyConversionTests
{
    [Fact]
    public async Task Unmapped_member_is_reported_before_any_column_changes_and_the_caller_can_roll_back()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var setup = connection.CreateCommand();
        setup.CommandText = """
            CREATE TABLE Ref (Owner TEXT, Assignee TEXT);
            INSERT INTO Ref VALUES ('42', '17');
            """;
        setup.ExecuteNonQuery();
        (string, string)[] columns = [("main.Ref", "Owner"), ("main.Ref", "Assignee")];
        var keys = new Dictionary<int, Guid> { [42] = Guid.NewGuid() };
        using var transaction = connection.BeginTransaction();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            MemberAccountKeyConversion.ConvertAsync(connection, transaction, keys, columns));
        Assert.Contains("17", error.Message);
        Assert.Contains("Assignee", error.Message);
        using var readOwner = ApplicationDatabase.CreateCommand(connection, transaction, "SELECT Owner FROM Ref");
        Assert.Equal("42", readOwner.ExecuteScalar());

        keys.Add(17, Guid.NewGuid());
        await MemberAccountKeyConversion.ConvertAsync(connection, transaction, keys, columns);
        Assert.Equal(keys[42].ToString("D"), readOwner.ExecuteScalar());
        transaction.Rollback();
        using var after = ApplicationDatabase.CreateCommand(connection, null, "SELECT Owner FROM Ref");
        Assert.Equal("42", after.ExecuteScalar());
    }

    [Fact]
    public async Task Rejects_two_members_sharing_a_key_and_invalid_column_declarations()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var transaction = connection.BeginTransaction();
        var duplicate = Guid.NewGuid();
        var keys = new Dictionary<int, Guid> { [13] = duplicate, [31] = duplicate };
        await Assert.ThrowsAsync<ArgumentException>(() => MemberAccountKeyConversion.ConvertAsync(connection, transaction, keys, []));
        keys.Remove(31);
        await Assert.ThrowsAsync<ArgumentException>(() => MemberAccountKeyConversion.ConvertAsync(connection, transaction, keys, [("Ref", "Owner+1")]));
    }
}
