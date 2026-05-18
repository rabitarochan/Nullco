using Nullco.Dialects;

namespace Nullco.Tests.Dialects;

public class DefaultDialectTests
{
    [Fact]
    public void ParameterPrefix_is_at_sign()
    {
        var dialect = DefaultDialect.Instance;

        Assert.Equal("@", dialect.ParameterPrefix);
    }

    [Fact]
    public void QuoteIdentifier_returns_identifier_as_is()
    {
        var dialect = DefaultDialect.Instance;

        Assert.Equal("users", dialect.QuoteIdentifier("users"));
        Assert.Equal("User", dialect.QuoteIdentifier("User"));
        Assert.Equal("user_name", dialect.QuoteIdentifier("user_name"));
    }

    [Fact]
    public void Instance_returns_a_shared_singleton()
    {
        Assert.Same(DefaultDialect.Instance, DefaultDialect.Instance);
    }

    [Fact]
    public void Instance_implements_IDialect()
    {
        IDialect dialect = DefaultDialect.Instance;

        Assert.Equal("@", dialect.ParameterPrefix);
        Assert.Equal("id", dialect.QuoteIdentifier("id"));
    }

    [Fact]
    public void SubqueryAliasUsesAs_is_true_by_default()
    {
        // v3.4 hotfix-A: ANSI 標準は subquery alias の前に AS を許容するため、
        // 既知でない dialect は AS を出す保守的 default ("...) AS __nullco_count_q") を採用する。
        Assert.True(DefaultDialect.Instance.SubqueryAliasUsesAs);
    }
}
