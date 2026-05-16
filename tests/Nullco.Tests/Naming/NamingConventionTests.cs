using Nullco.Naming;

namespace Nullco.Tests.Naming;

public class NamingConventionTests
{
    [Theory]
    [InlineData("Id", "id")]
    [InlineData("Name", "name")]
    [InlineData("UserName", "user_name")]
    [InlineData("CreatedAt", "created_at")]
    [InlineData("UserId", "user_id")]
    [InlineData("HTTPRequest", "http_request")]
    [InlineData("user_name", "user_name")]
    [InlineData("", "")]
    public void ToSnakeCase_converts_pascal_to_snake(string input, string expected)
    {
        Assert.Equal(expected, NamingConvention.ToSnakeCase(input));
    }
}
