using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Nullco.Emit;

namespace Nullco.Tests.Emit;

public class SqlOutputTests
{
    private static string Write(bool useRawStrings, params SqlPart[] parts)
    {
        var writer = new IndentedWriter();
        writer.Indent().Indent();
        writer.Write("x = ");
        SqlLiteralWriter.Write(writer, parts, useRawStrings);
        writer.WriteLine(";");
        return writer.ToString();
    }

    private static ExpressionSyntax Parse(string assignment, LanguageVersion version)
    {
        var tree = CSharpSyntaxTree.ParseText("class C { void M() {\n" + assignment + "} }", new CSharpParseOptions(version));
        Assert.Empty(tree.GetDiagnostics());
        return tree.GetRoot().DescendantNodes().OfType<AssignmentExpressionSyntax>().Single().Right;
    }

    [Theory]
    [InlineData("SELECT 1")]
    [InlineData("SELECT id\nFROM users\n\nWHERE id = @id")]
    [InlineData("SELECT id\r\nFROM users\r\n\r\nWHERE id = @id\r\n")]
    [InlineData("\n  SELECT \"id\", '\\d{2}'\n    FROM \"users\"\n")]
    [InlineData("SELECT \"\"\"x\"\"\", '{{}}' FROM t")]
    [InlineData("SELECT \t'\\' -- comment\n   \nFROM t")]
    [InlineData("SELECT 'a\rb'\u2028FROM\u0085t\u200b\0")]
    [InlineData("\"quoted\"")]
    [InlineData("")]
    public void Literals_keep_the_sql_exactly(string sql)
    {
        Assert.Equal(sql, Assert.IsType<LiteralExpressionSyntax>(Parse(Write(true, SqlPart.Text(sql)), LanguageVersion.CSharp11)).Token.Value);
        Assert.Equal(sql, Assert.IsType<LiteralExpressionSyntax>(Parse(Write(false, SqlPart.Text(sql)), LanguageVersion.CSharp9)).Token.Value);

        // 式を挟んでも、 前後の SQL は変わらない
        foreach (var (useRaw, version) in new[] { (true, LanguageVersion.CSharp11), (false, LanguageVersion.CSharp9) })
        {
            var expression = Assert.IsType<InterpolatedStringExpressionSyntax>(Parse(Write(useRaw, SqlPart.Text(sql), SqlPart.Expression("F(\"a\")"), SqlPart.Text(sql)), version));
            var text = string.Concat(expression.Contents.Select(c => c is not InterpolatedStringTextSyntax t ? "<>"
                : useRaw ? t.TextToken.ValueText : t.TextToken.ValueText.Replace("{{", "{").Replace("}}", "}")));
            Assert.Equal(sql + "<>" + sql, text);
        }
    }

    [Fact]
    public void Multi_line_sql_is_indented_with_the_code()
    {
        Assert.Equal("        x = \"\"\"\n            SELECT id\n            FROM users\n            \"\"\";\n", Write(true, SqlPart.Text("SELECT id\nFROM users")));
    }

    [Theory]
    [InlineData("SELECT id, name FROM users WHERE name = @name AND age BETWEEN @a AND @b OR x IS NULL ORDER BY name LIMIT 3",
        "SELECT id, name\nFROM users\nWHERE name = @name\n  AND age BETWEEN @a AND @b\n  OR x IS NULL\nORDER BY name\nLIMIT 3")]
    [InlineData("DELETE FROM users WHERE id IN (SELECT id FROM t WHERE a = 1 AND b = 2)", "DELETE FROM users\nWHERE id IN (SELECT id FROM t WHERE a = 1 AND b = 2)")]
    [InlineData("UPDATE users SET email = @email WHERE id = @id", "UPDATE users\nSET email = @email\nWHERE id = @id")]
    [InlineData("SELECT \"a FROM b\" FROM [x WHERE y] ORDER BY (SELECT NULL) OFFSET 0 ROWS FETCH NEXT 1 ROWS ONLY",
        "SELECT \"a FROM b\"\nFROM [x WHERE y]\nORDER BY (SELECT NULL)\nOFFSET 0 ROWS FETCH NEXT 1 ROWS ONLY")]
    [InlineData("SELECT id FROM t LIMIT 1 OFFSET 2", "SELECT id\nFROM t\nLIMIT 1 OFFSET 2")]
    public void Composed_sql_breaks_at_each_clause(string sql, string expected)
    {
        Assert.Equal(expected, SqlClauseFormatter.BreakClauses(sql));
    }
}
