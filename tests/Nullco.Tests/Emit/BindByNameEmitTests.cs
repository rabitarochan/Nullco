namespace Nullco.Tests.Emit;

public class BindByNameEmitTests : GeneratorTestBase
{
    private static string Generate(string dialect)
    {
        var (driver, _) = RunGeneratorWithDiagnostics($$"""
            using System.Data.Common;
            using Nullco;
            namespace Sample;
            [NullcoDialect("{{dialect}}")]
            public partial class Repo
            {
                private readonly DbConnection _connection = null!;
                [NullcoQuery("UPDATE t SET a = :a WHERE id = :id")]
                public partial int Update(int id, string a);
                [NullcoQuery("DELETE FROM t")]
                public partial int Clear();
                [NullcoStoredProcedure("p")]
                public partial int Call(int id);
            }
            """);
        return driver.GeneratedTrees.First(t => t.FilePath.EndsWith("Sample.Repo.g.cs")).ToString();
    }

    [Fact]
    public void Oracle_binds_text_commands_with_parameters_by_name()
        => Assert.Equal(2, Generate("Oracle").Split("NullcoDbCommand.BindByName(cmd);").Length);

    [Theory]
    [InlineData("Sqlite")]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    [InlineData("MySql")]
    public void Other_dialects_are_unchanged(string dialect) => Assert.DoesNotContain("BindByName", Generate(dialect));
}
