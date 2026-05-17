// v3.2 PR#15: NULL018 (DbParameter + [NullcoOutput] 未付与 warning) 専用テスト。
// 既存挙動 (Raw bind) は維持しつつ、 attribute を付けない使い方に対して教育目的 warning を発火する。

namespace Nullco.Tests.Parsing;

public class StoredProcedureNullcoOutputWarningTests : GeneratorTestBase
{
    private const string UserPoco = """
        namespace Sample;
        public record User(int Id, string Name);
        """;

    [Fact]
    public void NULL018_emits_when_DbParameter_has_no_NullcoOutput_attribute()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoStoredProcedure("sp_count_users")]
                public partial int CountUsers(DbParameter totalOut);
            }
            """;

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        var diag = driver.Diagnostics.FirstOrDefault(d => d.Id == "NULL018");
        Assert.NotNull(diag);
        Assert.Equal(Microsoft.CodeAnalysis.DiagnosticSeverity.Warning, diag!.Severity);
        Assert.Contains("totalOut", diag.GetMessage());
    }

    [Fact]
    public void NULL018_does_not_emit_when_NullcoOutput_attribute_is_present()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoStoredProcedure("sp_count_users")]
                public partial int CountUsers([NullcoOutput] DbParameter totalOut);
            }
            """;

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        Assert.DoesNotContain(driver.Diagnostics, d => d.Id == "NULL018");
    }

    [Fact]
    public void NULL018_does_not_block_existing_DbParameter_raw_bind_behavior()
    {
        // 既存挙動 (cmd.Parameters.Add(totalOut)) は warning 発火後も維持される。
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoStoredProcedure("sp_count_users")]
                public partial int CountUsers(DbParameter totalOut);
            }
            """;

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        // warning は出るが error にはならない
        Assert.Contains(driver.Diagnostics, d => d.Id == "NULL018");
        Assert.DoesNotContain(driver.Diagnostics, d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);

        var tree = driver.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs")).ToString();
        Assert.Contains("cmd.Parameters.Add(totalOut);", tree);
    }
}
