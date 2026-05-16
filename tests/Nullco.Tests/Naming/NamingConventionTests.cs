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

    [Theory]
    [InlineData("UserName", "user_name")]
    [InlineData("URL", "url")]
    [InlineData("HTMLParser", "html_parser")]
    [InlineData("userName", "user_name")]
    [InlineData("ID", "id")]
    [InlineData("userID", "user_id")]
    [InlineData("Id", "id")]
    [InlineData("", "")]
    public void Convert_snake_case(string input, string expected)
    {
        Assert.Equal(expected, NamingConvention.Convert(NamingConventionKind.SnakeCase, input));
    }

    [Theory]
    [InlineData("UserName", "UserName")]
    [InlineData("user_name", "user_name")]
    [InlineData("URL", "URL")]
    [InlineData("Id", "Id")]
    [InlineData("", "")]
    public void Convert_preserve(string input, string expected)
    {
        Assert.Equal(expected, NamingConvention.Convert(NamingConventionKind.Preserve, input));
    }

    [Theory]
    [InlineData("UserName", "userName")]
    [InlineData("URL", "url")]
    [InlineData("HTMLParser", "htmlParser")]
    [InlineData("userName", "userName")]
    [InlineData("ID", "id")]
    [InlineData("Id", "id")]
    [InlineData("", "")]
    public void Convert_camelCase(string input, string expected)
    {
        Assert.Equal(expected, NamingConvention.Convert(NamingConventionKind.CamelCase, input));
    }

    [Theory]
    [InlineData("userName", "UserName")]
    [InlineData("url", "Url")]
    [InlineData("UserName", "UserName")]
    [InlineData("URL", "URL")]
    [InlineData("id", "Id")]
    [InlineData("", "")]
    public void Convert_PascalCase(string input, string expected)
    {
        Assert.Equal(expected, NamingConvention.Convert(NamingConventionKind.PascalCase, input));
    }

    [Theory]
    [InlineData("UserName", "USER_NAME")]
    [InlineData("URL", "URL")]
    [InlineData("HTMLParser", "HTML_PARSER")]
    [InlineData("userName", "USER_NAME")]
    [InlineData("Id", "ID")]
    [InlineData("user_name", "USER_NAME")]
    [InlineData("", "")]
    public void Convert_UPPER_SNAKE_CASE(string input, string expected)
    {
        Assert.Equal(expected, NamingConvention.Convert(NamingConventionKind.UpperSnakeCase, input));
    }

    [Theory]
    [InlineData("snake_case", "SnakeCase")]
    [InlineData("Snake_Case", "SnakeCase")]
    [InlineData("preserve", "Preserve")]
    [InlineData("Preserve", "Preserve")]
    [InlineData("camelCase", "CamelCase")]
    [InlineData("CAMELCASE", "CamelCase")]
    [InlineData("PascalCase", "PascalCase")]
    [InlineData("pascalcase", "PascalCase")]
    [InlineData("UPPER_SNAKE_CASE", "UpperSnakeCase")]
    [InlineData("upper_snake_case", "UpperSnakeCase")]
    public void Resolve_known_conventions(string input, string expectedName)
    {
        var expected = (NamingConventionKind)System.Enum.Parse(typeof(NamingConventionKind), expectedName);
        Assert.Equal(expected, NamingConvention.Resolve(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("unknown")]
    [InlineData("kebab-case")]
    [InlineData("Custom:Foo.Bar")]
    public void Resolve_unknown_or_empty_falls_back_to_default_snake_case(string? input)
    {
        Assert.Equal(NamingConventionKind.SnakeCase, NamingConvention.Resolve(input));
    }
}
