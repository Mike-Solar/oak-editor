using Oak.Application;
using Xunit;

namespace Oak.Application.Tests;

public class PostgresLibraryTests
{
    [Theory]
    [InlineData("postgres://u:p%40ss@[2001:db8::1]/db?sslmode=verify-full", "quercusdb+pg://u:p%40ss@[2001:db8::1]:5432/db?sslmode=verify-full")]
    [InlineData("postgresql://u:p@localhost:6543/db", "quercusdb+pg://u:p@localhost:6543/db?sslmode=verify-full")]
    [InlineData("quercusdb+pg://u:p@localhost/db", "quercusdb+pg://u:p@localhost:5432/db?sslmode=verify-full")]
    [InlineData("postgres://localhost/db", "quercusdb+pg://localhost:5432/db?sslmode=verify-full")]
    [InlineData("postgres://oak@localhost/db", "quercusdb+pg://oak@localhost:5432/db?sslmode=verify-full")]
    public void ConvertsValidAddresses(string input, string expected)
    {
        var result = PostgresLibrary.Parse(input);
        using var target = new LibraryTarget(result);
        Assert.True(target.Remote);
        Assert.Equal("PostgreSQL", target.Path);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        target.WriteLocation(writer);
        stream.Position = 0;
        using var reader = new BinaryReader(stream);
        Assert.Equal(expected, reader.ReadString());
        target.Dispose();
        Assert.Throws<ObjectDisposedException>(() => target.Verify());
        Assert.Equal("PostgreSQL", result.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("postgres://localhost?host=other/db")]
    [InlineData("postgres://%2Ftmp/db")]
    [InlineData("postgres://localhost/db?host=other")]
    [InlineData("postgres://localhost/db?ssl-mode=disable")]
    [InlineData("postgres://localhost/db?sslmode=verify-full&sslmode=disable")]
    [InlineData("postgres://localhost/db?")]
    [InlineData("postgres://localhost:/db")]
    [InlineData("postgres://localhost/db/other")]
    [InlineData("postgres://localhost/..")]
    [InlineData("postgres://localhost/%2e")]
    [InlineData("postgres://localhost/db%")]
    [InlineData("postgres://localhost/db%fZ")]
    [InlineData("postgres://@localhost/db")]
    [InlineData("postgres://:secret@localhost/db")]
    [InlineData("postgres://a@b@localhost/db")]
    [InlineData("postgres:///db")]
    [InlineData("postgres://host")]
    [InlineData("postgres://host/db\0")]
    [InlineData("postgres://host/db\\path")]
    [InlineData("missing")]
    [InlineData("postgres://localhost/bad name")]
    [InlineData(" ")]
    [InlineData("http://u:p@localhost/db")]
    [InlineData("postgres://u:p@localhost:abc/db")]
    [InlineData("postgres://u:p@localhost:0/db")]
    [InlineData("postgres://u:p@localhost:65536/db")]
    [InlineData("postgres://u:p@localhost/db#secret")]
    [InlineData("postgres://u:p@localhost/db?project=secret")]
    [InlineData("postgres://u:p@localhost/db?%70roject=secret")]
    [InlineData("postgres://u:p@localhost/db?%2570roject=secret")]
    [InlineData("postgres://u:p%0Ass@localhost/db")]
    [InlineData("postgres://u:p%ZZss@localhost/db")]
    [InlineData("postgres://u:p@localhost/")]
    public void RejectsInvalidAddresses(string? input)
    {
        var ex = Assert.Throws<ArgumentException>(() => PostgresLibrary.Parse(input!));
        Assert.Equal("address", ex.ParamName);
    }

    [Fact]
    public void ErrorsHidePasswordsAndQueryFields()
    {
        var ex = Assert.Throws<ArgumentException>(() =>
            PostgresLibrary.Parse("postgres://u:topsecret@localhost/db?project=hidden"));
        Assert.DoesNotContain("topsecret", ex.Message);
        Assert.DoesNotContain("project", ex.Message);
        Assert.DoesNotContain("hidden", ex.Message);
    }
}
