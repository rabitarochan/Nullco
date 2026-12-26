using Microsoft.CodeAnalysis;

namespace Nullco.Tests;

public class DiagnosticsTests : GeneratorTestBase
{
    private const string UserPoco = """
        namespace Sample;
        public record User(int Id, string Name, string? Email);
        """;

    [Fact]
    public void All_NULL_descriptors_are_defined()
    {
        // v3.0 で NULL012 を deprecate (Removed)。 v3.2 PR#15 で NULL016/017/018 を追加。
        // 現存する descriptor 全件と一致することを確認。
        var d = typeof(Nullco.Diagnostics.Diagnostics);
        var expected = new[]
        {
            "NULL001", "NULL002", "NULL003", "NULL004", "NULL005", "NULL006",
            "NULL007", "NULL008", "NULL009", "NULL010", "NULL011",
            "NULL013",
            "NULL016", "NULL017", "NULL018", "NULL019", "NULL020", "NULL021", "NULL022",
        };
        var actual = d.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.FieldType == typeof(DiagnosticDescriptor))
            .Select(f => ((DiagnosticDescriptor)f.GetValue(null)!).Id)
            .ToArray();

        foreach (var id in expected)
        {
            Assert.Contains(id, actual);
        }
        Assert.Equal(expected.Length, actual.Length);
        Assert.DoesNotContain("NULL012", actual);
    }

    [Fact]
    public void NULL001_method_not_partial_emits_diagnostic()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public User? Find(int id) => null;
            }
            """;

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        Assert.Contains(driver.Diagnostics, d => d.Id == "NULL001");
    }

    [Fact]
    public void NULL002_class_not_partial_emits_diagnostic()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public partial User? Find(int id);
            }
            """;

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        Assert.Contains(driver.Diagnostics, d => d.Id == "NULL002");
    }

    [Fact]
    public void NULL003_unresolved_connection_emits_diagnostic()
    {
        var source = $$"""
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public partial User? Find(int id);
            }
            """;

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        Assert.Contains(driver.Diagnostics, d => d.Id == "NULL003");
    }

    [Fact]
    public void NULL004_placeholder_unmatched_emits_diagnostic()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id AND name = @missing")]
                public partial User? Find(int id);
            }
            """;

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        Assert.Contains(driver.Diagnostics, d => d.Id == "NULL004");
    }

    [Fact]
    public void NULL005_unused_parameter_emits_warning()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public partial User? Find(int id, string unusedName);
            }
            """;

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        var d = driver.Diagnostics.FirstOrDefault(d => d.Id == "NULL005");
        Assert.NotNull(d);
        Assert.Equal(DiagnosticSeverity.Warning, d!.Severity);
    }

    [Fact]
    public void NULL006_unsupported_return_type_emits_diagnostic()
    {
        var source = """
            using System.Collections.Generic;
            using System.Data.Common;
            using Nullco;

            namespace Sample;

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT 1, 2")]
                public partial Dictionary<int, string> Get();
            }
            """;

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        Assert.Contains(driver.Diagnostics, d => d.Id == "NULL006");
    }

    [Fact]
    public void NULL007_multiple_transactions_emits_diagnostic()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public partial User? Find(int id, DbTransaction? a, DbTransaction? b);
            }
            """;

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        Assert.Contains(driver.Diagnostics, d => d.Id == "NULL007");
    }

    [Fact]
    public void NULL009_empty_query_emits_diagnostic()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("")]
                public partial User? Find(int id);
            }
            """;

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        Assert.Contains(driver.Diagnostics, d => d.Id == "NULL009");
    }

    [Fact]
    public void NULL010_collection_outside_in_clause_emits_diagnostic()
    {
        var source = $$"""
            using System.Collections.Generic;
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @ids")]
                public partial List<User> ByIds(IEnumerable<int> ids);
            }
            """;

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        Assert.Contains(driver.Diagnostics, d => d.Id == "NULL010");
    }

    [Fact]
    public void NULL011_unknown_dialect_is_reported_via_DialectRegistry()
    {
        var resolved = Nullco.Dialects.DialectRegistry.Resolve("NotARealDialect");
        Assert.Null(resolved);
    }

    [Fact]
    public void NULL008_descriptor_is_defined_even_if_not_currently_fired()
    {
        Assert.Equal("NULL008", Nullco.Diagnostics.Diagnostics.Null008EntityColumnUnresolved.Id);
        Assert.Equal(DiagnosticSeverity.Error, Nullco.Diagnostics.Diagnostics.Null008EntityColumnUnresolved.DefaultSeverity);
    }

    [Fact]
    public void NULL008_emits_when_select_column_does_not_match_entity_member()
    {
        // SELECT に存在しない列 "nonexistent" を投影 → NULL008
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email, nonexistent FROM users WHERE id = @id")]
                public partial User? Find(int id);
            }
            """;

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        var diag = driver.Diagnostics.FirstOrDefault(d => d.Id == "NULL008");
        Assert.NotNull(diag);
        Assert.Contains("nonexistent", diag!.GetMessage());
    }

    [Fact]
    public void NULL008_does_not_emit_for_select_star()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT * FROM users WHERE id = @id")]
                public partial User? Find(int id);
            }
            """;

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        Assert.DoesNotContain(driver.Diagnostics, d => d.Id == "NULL008");
    }

    [Fact]
    public void NULL008_does_not_emit_when_alias_matches_entity_member()
    {
        // 列名 user_id は entity に無いが、 alias name → name (Entity の Name) で一致
        // (User は snake_case 変換で id/name/email になる)
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT u.id, u.full_name AS name, u.email FROM users u WHERE u.id = @id")]
                public partial User? Find(int id);
            }
            """;

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        Assert.DoesNotContain(driver.Diagnostics, d => d.Id == "NULL008");
    }

    // ---------- NULL013 Query Derivation failure diagnostic ----------

    [Fact]
    public void NULL013_descriptor_exists()
    {
        Assert.Equal("NULL013", Nullco.Diagnostics.Diagnostics.Null013QueryDerivationFailed.Id);
        Assert.Equal(DiagnosticSeverity.Warning, Nullco.Diagnostics.Diagnostics.Null013QueryDerivationFailed.DefaultSeverity);
    }

    [Fact]
    public void NULL013_emits_when_method_name_has_unknown_property()
    {
        // FindByNonexistentColumn → entity に NonexistentColumn が無い → NULL013
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                public partial User? FindByNonexistentColumn(string nonexistentColumn);
            }
            """;

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        var diag = driver.Diagnostics.FirstOrDefault(d => d.Id == "NULL013");
        Assert.NotNull(diag);
        Assert.Contains("FindByNonexistentColumn", diag!.GetMessage());
    }

    [Fact]
    public void NULL013_emits_when_predicate_count_does_not_match_parameter_count()
    {
        // FindByName は predicate=1 (Name) なのに parameters=0 → mismatch → NULL013
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                public partial User? FindByName();
            }
            """;

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        Assert.Contains(driver.Diagnostics, d => d.Id == "NULL013");
    }

    [Fact]
    public void Query_Derivation_does_not_emit_NULL013_for_unrecognized_verb()
    {
        // "DoSomething" は verb (Find/Get/Count/Delete/Top/First) ではないので derivation 対象外。
        // この場合は NULL013 を出さず、 silently 派生対象外として扱う (ユーザーは CS8795 で気付く)。
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                public partial User? DoSomethingByName(string name);
            }
            """;

        var (driver, _) = RunGeneratorWithDiagnostics(source);

        Assert.DoesNotContain(driver.Diagnostics, d => d.Id == "NULL013");
    }

    [Fact]
    public void NULL013_failure_suppresses_CS8795_via_stub_partial_implementation()
    {
        // v3.0 N-2: derivation 失敗時 (NULL013 発火) に partial method の stub 実装を emit し、
        // ユーザーコード側で CS8795 (partial method without implementation) が消えることを検証する。
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                public partial User? FindByNonexistentColumn(string nonexistentColumn);
            }
            """;

        var (driver, compileDiagnostics) = RunGeneratorWithDiagnostics(source);

        // NULL013 は従来通り発火 (ユーザーへ derivation 失敗の理由を伝える)
        Assert.Contains(driver.Diagnostics, d => d.Id == "NULL013");
        // partial stub が emit されているため CS8795 は出ない
        Assert.DoesNotContain(compileDiagnostics, d => d.Id == "CS8795");
    }

    [Fact]
    public void NULL013_failure_stub_suppresses_CS8795_for_predicate_parameter_mismatch()
    {
        // 三角測量: 別経路 (predicate 数と method parameter 数の不一致) でも stub emit され
        // CS8795 が抑止されること。
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                public partial User? FindByName();
            }
            """;

        var (driver, compileDiagnostics) = RunGeneratorWithDiagnostics(source);

        Assert.Contains(driver.Diagnostics, d => d.Id == "NULL013");
        Assert.DoesNotContain(compileDiagnostics, d => d.Id == "CS8795");
    }
}
