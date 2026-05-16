namespace Nullco.Tests.Parsing;

public class AutoSelectGeneratorIntegrationTests : GeneratorTestBase
{
    [Fact]
    public void Generator_expands_SelectStar_in_inline_query()
    {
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

                [NullcoQuery("SELECT * FROM users")]
                public partial IEnumerable<User> All();
            }
            """;

        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Sqlite",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(source, props);

        var generated = driver.GeneratedTrees
            .Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"))
            .ToString();

        Assert.Contains("SELECT id, user_name FROM users", generated);
        Assert.DoesNotContain("SELECT * FROM users", generated);
    }

    [Fact]
    public void Generator_expands_SelectStar_in_query_file()
    {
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

                [NullcoQueryFile("Queries/AllUsers.sql")]
                public partial IEnumerable<User> All();
            }
            """;

        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Sqlite",
        };
        var files = new Dictionary<string, string>
        {
            ["/proj/Queries/AllUsers.sql"] = "SELECT * FROM users",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(source, props, files);

        var generated = driver.GeneratedTrees
            .Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"))
            .ToString();

        Assert.Contains("SELECT id, user_name FROM users", generated);
        Assert.DoesNotContain("SELECT * FROM users", generated);
    }

    [Fact]
    public void Generator_does_not_expand_SelectStar_for_Scalar_return_type()
    {
        // Scalar 戻り値 (int) では Entity が無いため SELECT * の展開対象外。
        // COUNT(*) のような SQL が誤って書き換わらないことを保証する。
        var source = """
            using System.Data.Common;
            using Nullco;

            namespace Sample;

            public partial class CountRepository
            {
                private DbConnection _connection = null!;

                [NullcoQuery("SELECT COUNT(*) FROM users")]
                public partial int CountAll();
            }
            """;

        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Sqlite",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(source, props);

        var generated = driver.GeneratedTrees
            .Single(t => t.FilePath.EndsWith("Sample.CountRepository.g.cs"))
            .ToString();

        Assert.Contains("SELECT COUNT(*) FROM users", generated);
    }

    [Fact]
    public void Generator_does_not_modify_explicit_column_list()
    {
        // 手書きの列指定 (SELECT id, user_name FROM users) は触らずそのまま保持。
        var source = """
            using System.Data.Common;
            using System.Collections.Generic;
            using Nullco;

            namespace Sample;

            public class User
            {
                public int Id { get; init; }
                public string UserName { get; init; } = "";
                public string Email { get; init; } = "";
            }

            public partial class UserRepository
            {
                private DbConnection _connection = null!;

                [NullcoQuery("SELECT id, user_name FROM users")]
                public partial IEnumerable<User> AllPartial();
            }
            """;

        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Sqlite",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(source, props);

        var generated = driver.GeneratedTrees
            .Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"))
            .ToString();

        // 手書き列はそのまま (email は追加されない)
        Assert.Contains("SELECT id, user_name FROM users", generated);
        Assert.DoesNotContain("SELECT id, user_name, email", generated);
    }

    [Fact]
    public void Generator_expands_SelectStar_with_PascalCase_naming_convention()
    {
        // 命名規約が PascalCase の場合は、 展開後の SQL 列名も PascalCase であること。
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

                [NullcoQuery("SELECT * FROM users")]
                public partial IEnumerable<User> All();
            }
            """;

        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoDialect"] = "Sqlite",
            ["build_property.NullcoNamingConvention"] = "PascalCase",
        };

        var (driver, _) = RunGeneratorWithDiagnostics(source, props);

        var generated = driver.GeneratedTrees
            .Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"))
            .ToString();

        Assert.Contains("SELECT Id, UserName FROM users", generated);
        Assert.DoesNotContain("user_name", generated);
    }
}
