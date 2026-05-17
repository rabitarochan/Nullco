using Microsoft.CodeAnalysis;

namespace Nullco.Tests.Parsing;

public class QueryFileResolutionTests : GeneratorTestBase
{
    [Fact]
    public void QueryFile_attribute_loads_SQL_from_matching_additional_file()
    {
        var source = """
            using System.Data.Common;
            using Nullco;

            namespace Sample;

            public partial class FakeRepository
            {
                private DbConnection _connection = null!;

                [NullcoQueryFile("Queries/GetOne.sql")]
                public partial int GetOne();
            }
            """;

        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Sqlite",
        };
        var files = new Dictionary<string, string>
        {
            ["/proj/Queries/GetOne.sql"] = "SELECT 1",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(source, props, files);

        // NULL009 (empty SQL) must NOT fire because the SQL was loaded from the file.
        Assert.DoesNotContain(driver.Diagnostics, d => d.Id == "NULL009");
        var generated = driver.GeneratedTrees.SingleOrDefault(t => t.FilePath.EndsWith("Sample.FakeRepository.g.cs"));
        Assert.NotNull(generated);
        Assert.Contains("SELECT 1", generated!.ToString());
    }

    [Fact]
    public void QueryFile_attribute_with_missing_file_emits_NULL016_not_NULL009()
    {
        // v3.2 PR#15: NULL016 (ファイル未発見専用) に分離。 NULL009 (empty SQL) は発火しない。
        var source = """
            using System.Data.Common;
            using Nullco;

            namespace Sample;

            public partial class FakeRepository
            {
                private DbConnection _connection = null!;

                [NullcoQueryFile("Queries/Missing.sql")]
                public partial int GetMissing();
            }
            """;

        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Sqlite",
        };
        var files = new Dictionary<string, string>
        {
            ["/proj/Queries/Other.sql"] = "SELECT 1",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(source, props, files);

        Assert.Contains(driver.Diagnostics, d => d.Id == "NULL016");
        Assert.DoesNotContain(driver.Diagnostics, d => d.Id == "NULL009");
    }

    [Fact]
    public void NULL016_message_includes_attribute_path()
    {
        var source = """
            using System.Data.Common;
            using Nullco;

            namespace Sample;

            public partial class FakeRepository
            {
                private DbConnection _connection = null!;

                [NullcoQueryFile("Queries/NotThere.sql")]
                public partial int GetX();
            }
            """;

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        var diag = driver.Diagnostics.FirstOrDefault(d => d.Id == "NULL016");
        Assert.NotNull(diag);
        Assert.Contains("Queries/NotThere.sql", diag!.GetMessage());
    }

    [Fact]
    public void NULL016_is_error_severity()
    {
        var source = """
            using System.Data.Common;
            using Nullco;

            namespace Sample;

            public partial class FakeRepository
            {
                private DbConnection _connection = null!;

                [NullcoQueryFile("does-not-exist.sql")]
                public partial int GetX();
            }
            """;

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        var diag = driver.Diagnostics.FirstOrDefault(d => d.Id == "NULL016");
        Assert.NotNull(diag);
        Assert.Equal(Microsoft.CodeAnalysis.DiagnosticSeverity.Error, diag!.Severity);
    }

    [Fact]
    public void NULL009_still_fires_when_file_is_found_but_empty()
    {
        // 排他性: ファイル自体は存在するが SQL が空 → NULL009 (NULL016 ではない)
        var source = """
            using System.Data.Common;
            using Nullco;

            namespace Sample;

            public partial class FakeRepository
            {
                private DbConnection _connection = null!;

                [NullcoQueryFile("Queries/Empty.sql")]
                public partial int GetEmpty();
            }
            """;

        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Sqlite",
        };
        var files = new Dictionary<string, string>
        {
            ["/proj/Queries/Empty.sql"] = string.Empty,
        };

        var (driver, _) = RunGeneratorWithDiagnostics(source, props, files);

        Assert.Contains(driver.Diagnostics, d => d.Id == "NULL009");
        Assert.DoesNotContain(driver.Diagnostics, d => d.Id == "NULL016");
    }

    [Fact]
    public void Both_NullcoQuery_and_NullcoQueryFile_prefers_inline_SQL()
    {
        var source = """
            using System.Data.Common;
            using Nullco;

            namespace Sample;

            public partial class FakeRepository
            {
                private DbConnection _connection = null!;

                [NullcoQuery("SELECT 42 AS inline_marker")]
                [NullcoQueryFile("Queries/Other.sql")]
                public partial int Get();
            }
            """;

        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Sqlite",
        };
        var files = new Dictionary<string, string>
        {
            ["/proj/Queries/Other.sql"] = "SELECT 99 AS file_marker",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(source, props, files);

        var generated = driver.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.FakeRepository.g.cs")).ToString();
        Assert.Contains("inline_marker", generated);
        Assert.DoesNotContain("file_marker", generated);
    }

    [Fact]
    public void QueryFile_path_resolves_by_suffix_match()
    {
        var source = """
            using System.Data.Common;
            using Nullco;

            namespace Sample;

            public partial class FakeRepository
            {
                private DbConnection _connection = null!;

                [NullcoQueryFile("Queries/Suffix.sql")]
                public partial int GetSuffix();
            }
            """;

        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Sqlite",
        };
        // attribute は relative ("Queries/Suffix.sql"), AdditionalText.Path は絶対
        var files = new Dictionary<string, string>
        {
            ["/abs/path/to/proj/Queries/Suffix.sql"] = "SELECT 123 AS suffix_marker",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(source, props, files);

        Assert.DoesNotContain(driver.Diagnostics, d => d.Id == "NULL009");
        var text = driver.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.FakeRepository.g.cs")).ToString();
        Assert.Contains("suffix_marker", text);
    }

    [Fact]
    public void QueryFile_path_match_is_case_insensitive_for_Windows_paths()
    {
        var source = """
            using System.Data.Common;
            using Nullco;

            namespace Sample;

            public partial class FakeRepository
            {
                private DbConnection _connection = null!;

                [NullcoQueryFile("queries/case.sql")]
                public partial int GetCase();
            }
            """;

        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Sqlite",
        };
        var files = new Dictionary<string, string>
        {
            [@"C:\Proj\Queries\Case.sql"] = "SELECT 7 AS case_marker",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(source, props, files);

        Assert.DoesNotContain(driver.Diagnostics, d => d.Id == "NULL009");
        var text = driver.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.FakeRepository.g.cs")).ToString();
        Assert.Contains("case_marker", text);
    }

    [Fact]
    public void Generator_emits_collection_repository_when_SQL_loaded_from_file()
    {
        // file から読んだ SQL が後段 (ParameterBinder, EntityShapeAnalyzer, RepositoryEmitter)
        // にちゃんと流れて、 collection を返す repository が end-to-end で生成されることを確認する
        var source = """
            using System.Data.Common;
            using System.Collections.Generic;
            using Nullco;

            namespace Sample;

            public class User
            {
                public int Id { get; init; }
                public string UserName { get; init; } = "";
            }

            public partial class UserRepository
            {
                private DbConnection _connection = null!;

                [NullcoQueryFile("Queries/Users.sql")]
                public partial IEnumerable<User> All();
            }
            """;

        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Sqlite",
        };
        var files = new Dictionary<string, string>
        {
            ["/proj/Queries/Users.sql"] = "SELECT id, user_name FROM users",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(source, props, files);

        Assert.DoesNotContain(driver.Diagnostics, d => d.Id == "NULL009");
        var generated = driver.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs")).ToString();
        Assert.Contains("SELECT id, user_name FROM users", generated);
        Assert.Contains("GetOrdinal(\"id\")", generated);
        Assert.Contains("GetOrdinal(\"user_name\")", generated);
    }

    [Fact]
    public void GeneratorTestBase_accepts_additionalFiles_overload_without_breaking()
    {
        var source = """
            using System.Data.Common;
            using Nullco;

            namespace Sample;

            public partial class FakeRepository
            {
                private DbConnection _connection = null!;

                [NullcoQuery("SELECT 1")]
                public partial int GetOne();
            }
            """;

        var files = new Dictionary<string, string>
        {
            ["/proj/Queries/Dummy.sql"] = "-- ignored",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(
            source,
            globalBuildProperties: null,
            additionalFiles: files);

        // The simple repository should still generate when only an unrelated additional file is present.
        Assert.Contains(driver.GeneratedTrees, t => t.FilePath.EndsWith("Sample.FakeRepository.g.cs"));
    }
}
