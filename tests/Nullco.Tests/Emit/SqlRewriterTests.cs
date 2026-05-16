using Nullco.Emit;
using Nullco.Models;

namespace Nullco.Tests.Emit;

public class SqlRewriterTests
{
    private static ParameterModel Col(string name) =>
        new(name, "System.Collections.Generic.IEnumerable<int>", ParameterKind.InClauseCollection, IsNullable: false);

    private static ParameterModel Scalar(string name, string type = "int") =>
        new(name, type, ParameterKind.Scalar, IsNullable: false);

    [Fact]
    public void No_IN_clause_returns_empty_expansions()
    {
        var sql = "SELECT * FROM users WHERE id = @id";

        var result = SqlRewriter.Analyze(sql, new[] { Scalar("id") });

        Assert.False(result.HasInClauseExpansion);
        Assert.Equal(0, result.Expansions.Length);
    }

    [Fact]
    public void IN_with_collection_param_emits_expansion()
    {
        var sql = "SELECT * FROM users WHERE id IN (@ids)";

        var result = SqlRewriter.Analyze(sql, new[] { Col("ids") });

        Assert.True(result.HasInClauseExpansion);
        Assert.Equal(1, result.Expansions.Length);
        Assert.Equal("ids", result.Expansions[0].ParamName);
    }

    [Fact]
    public void IN_with_scalar_param_is_not_expanded()
    {
        var sql = "SELECT * FROM users WHERE id IN (@id)";

        var result = SqlRewriter.Analyze(sql, new[] { Scalar("id") });

        Assert.False(result.HasInClauseExpansion);
    }

    [Fact]
    public void Multiple_IN_clauses_each_produce_an_expansion()
    {
        var sql = "SELECT * FROM users WHERE id IN (@ids) OR name IN (@names)";

        var result = SqlRewriter.Analyze(sql, new[] { Col("ids"), Col("names") });

        Assert.True(result.HasInClauseExpansion);
        Assert.Equal(2, result.Expansions.Length);
    }

    [Fact]
    public void IN_case_insensitive()
    {
        var sql = "select * from users where id in (@ids)";

        var result = SqlRewriter.Analyze(sql, new[] { Col("ids") });

        Assert.True(result.HasInClauseExpansion);
    }

    [Fact]
    public void Expansion_records_position_in_sql()
    {
        var sql = "SELECT * FROM users WHERE id IN (@ids)";

        var result = SqlRewriter.Analyze(sql, new[] { Col("ids") });

        Assert.True(result.Expansions[0].Position > 0);
    }
}
