using System.Data;
using Javbuddy.Data;

namespace Javbuddy.Tests.Data;

public class ReusedCommandConnectionTests
{
    [Fact]
    public void CreateCommand_ReusesADisposedCommand_ResetToANewOnes()
    {
        using var connection = Open();
        var first = connection.CreateCommand();
        first.CommandText = "SELECT $value";
        first.Parameters.AddWithValue("$value", 1);
        first.CommandTimeout = 7;
        Assert.Equal(1L, first.ExecuteScalar());
        first.Dispose();

        using var transaction = connection.BeginTransaction();
        using var second = connection.CreateCommand();

        Assert.Same(first, second);
        Assert.Empty(second.Parameters);
        Assert.Same(transaction, second.Transaction);
        Assert.Equal(connection.DefaultTimeout, second.CommandTimeout);
        second.CommandText = "SELECT $value";
        second.Parameters.AddWithValue("$value", "two");
        Assert.Equal("two", second.ExecuteScalar());
    }

    [Fact]
    public void CreateCommand_GivesAnotherCommandWhileOneIsInUse()
    {
        using var connection = Open();
        using var reading = connection.CreateCommand();
        reading.CommandText = "SELECT 1 UNION SELECT 2";
        using var reader = reading.ExecuteReader();
        Assert.True(reader.Read());

        using var other = connection.CreateCommand();
        other.CommandText = "SELECT 3";

        Assert.NotSame(reading, other);
        Assert.Equal(3L, other.ExecuteScalar());
        Assert.True(reader.Read());
        Assert.Equal(2L, reader.GetInt64(0));
    }

    [Fact]
    public void Close_DisposesTheKeptCommand_AndTheConnectionCanBeOpenedAgain()
    {
        using var connection = Open();
        var before = connection.CreateCommand();
        before.CommandText = "SELECT 1";
        before.ExecuteScalar();
        before.Dispose();

        connection.Close();
        Assert.Equal(ConnectionState.Closed, connection.State);
        connection.Open();

        using var after = connection.CreateCommand();
        Assert.NotSame(before, after);
        after.CommandText = "SELECT 2";
        Assert.Equal(2L, after.ExecuteScalar());
    }

    private static ReusedCommandConnection Open()
    {
        var connection = new ReusedCommandConnection("Data Source=:memory:;Pooling=False");
        connection.Open();
        return connection;
    }
}
