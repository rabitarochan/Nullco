namespace Nullco.Tests.Parsing;

public class QueryDerivationGeneratorTests : GeneratorTestBase
{
    private const string UserPoco = """
        namespace Sample;
        [Nullco.NullcoTable("users")]
        public record User(int Id, string Name, string? Email);
        """;

    [Fact]
    public void Generator_emits_repository_code_for_derived_FindByEmail()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                public partial User? FindByEmail(string email);
            }
            """;

        var result = RunGenerator(source);

        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = GeneratedText.SingleLine(tree.GetText().ToString());

        Assert.Contains("FindByEmail", text);
        Assert.Contains("SELECT id, name, email FROM users WHERE email = @email", text);
    }

    [Fact]
    public void Generator_skips_derivation_when_NullcoQuery_attribute_present()
    {
        // [NullcoQuery] が付いている場合は inline SQL が優先され、 derivation はオフ
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE email = @email LIMIT 99")]
                public partial User? FindByEmail(string email);
            }
            """;

        var result = RunGenerator(source);

        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = GeneratedText.SingleLine(tree.GetText().ToString());

        Assert.Contains("LIMIT 99", text); // inline SQL がそのまま使われる
    }

    [Fact]
    public void Generator_emits_correct_param_binding_for_derived_method()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                public partial User? FindByEmail(string email);
            }
            """;

        var result = RunGenerator(source);

        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = GeneratedText.SingleLine(tree.GetText().ToString());

        // パラメータ binding が出ていること (具体の API は Emitter 依存だが、 email parameter が登場することは保証)
        Assert.Contains("email", text);
        Assert.Contains("FindByEmail", text);
        Assert.Contains("SELECT id, name, email FROM users WHERE email = @email", text);
    }

    [Fact]
    public void Generator_falls_back_to_classname_snake_case_when_no_NullcoTable()
    {
        // [NullcoTable] なし: class 名 "Account" → snake_case で "account" (複数形化はしない)
        var source = """
            using System.Data.Common;
            using Nullco;

            namespace Sample;

            public record Account(int Id, string Name);

            public partial class AccountRepository
            {
                private readonly DbConnection _connection = null!;

                public partial Account? FindById(int id);
            }
            """;

        var result = RunGenerator(source);

        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.AccountRepository.g.cs"));
        var text = GeneratedText.SingleLine(tree.GetText().ToString());

        Assert.Contains("FROM account WHERE id = @id", text);
    }

    // ============================================================================
    // v3.2 PR#10: Query Derivation 述語拡張 (Between/Like/In/IsNull/IsNotNull/Not/
    //                                       NotLike/NotIn/StartsWith/EndsWith/Contains)
    // ============================================================================

    private const string ExtendedPoco = """
        namespace Sample;
        [Nullco.NullcoTable("users")]
        public record User(int Id, string Name, string? Email, int Age, System.DateTime? DeletedAt);
        """;

    [Fact]
    public void Generator_derives_FindByAgeBetween_with_BETWEEN_AND()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{ExtendedPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;
                public partial System.Collections.Generic.List<User> FindByAgeBetween(int low, int high);
            }
            """;
        var result = RunGenerator(source);
        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = GeneratedText.SingleLine(tree.GetText().ToString());
        Assert.Contains("WHERE age BETWEEN @low AND @high", text);
    }

    [Fact]
    public void Generator_derives_FindByDeletedAtIsNull_with_IS_NULL()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{ExtendedPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;
                public partial System.Collections.Generic.List<User> FindByDeletedAtIsNull();
            }
            """;
        var result = RunGenerator(source);
        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = GeneratedText.SingleLine(tree.GetText().ToString());
        Assert.Contains("WHERE deleted_at IS NULL", text);
    }

    [Fact]
    public void Generator_derives_FindByDeletedAtIsNotNull_with_IS_NOT_NULL()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{ExtendedPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;
                public partial System.Collections.Generic.List<User> FindByDeletedAtIsNotNull();
            }
            """;
        var result = RunGenerator(source);
        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = GeneratedText.SingleLine(tree.GetText().ToString());
        Assert.Contains("WHERE deleted_at IS NOT NULL", text);
    }

    [Fact]
    public void Generator_derives_FindByNameLike()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{ExtendedPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;
                public partial System.Collections.Generic.List<User> FindByNameLike(string name);
            }
            """;
        var result = RunGenerator(source);
        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = GeneratedText.SingleLine(tree.GetText().ToString());
        Assert.Contains("WHERE name LIKE @name", text);
    }

    [Fact]
    public void Generator_derives_FindByEmailNot_with_not_equal()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{ExtendedPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;
                public partial System.Collections.Generic.List<User> FindByEmailNot(string email);
            }
            """;
        var result = RunGenerator(source);
        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = GeneratedText.SingleLine(tree.GetText().ToString());
        Assert.Contains("WHERE email != @email", text);
    }

    [Fact]
    public void Generator_derives_FindByIdIn_with_IN_clause_expansion()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{ExtendedPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;
                public partial System.Collections.Generic.List<User> FindByIdIn(System.Collections.Generic.IEnumerable<int> id);
            }
            """;
        var result = RunGenerator(source);
        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = GeneratedText.SingleLine(tree.GetText().ToString());
        // IN expansion 経路: SQL は静的に "IN (@id)" を含まず、 動的 SQL builder が
        // "WHERE id IN (" + "@id_0, @id_1, ..." + ")" を組み立てる
        Assert.Contains("WHERE id IN (", text);
        // 動的 SQL 経路: __id の expansion + パラメータループが emit されていること
        Assert.Contains("IN ({idNames})", text);
        Assert.Contains("AddList(cmd, \"@id_\", idList)", text);
    }

    [Fact]
    public void Generator_derives_FindByNameStartsWith_emits_wrap_local()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{ExtendedPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;
                public partial System.Collections.Generic.List<User> FindByNameStartsWith(string name);
            }
            """;
        var result = RunGenerator(source);
        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = GeneratedText.SingleLine(tree.GetText().ToString());
        Assert.Contains("WHERE name LIKE @wrapNameStartsWith ESCAPE '!'", text);
        // wrap 用 ローカル変数が冒頭で emit されていること (C# 側 wrap、 dialect 非依存)
        // v3.4 hotfix-B: letter 始まり ("wrap" prefix + PascalCase(src)) で Oracle bind 名規則準拠。
        Assert.Contains("var wrapNameStartsWith = NullcoDbParameter.EscapeLike(name) + \"%\";", text);
    }

    [Fact]
    public void Generator_derives_FindByNameEndsWith_emits_wrap_local()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{ExtendedPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;
                public partial System.Collections.Generic.List<User> FindByNameEndsWith(string name);
            }
            """;
        var result = RunGenerator(source);
        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = GeneratedText.SingleLine(tree.GetText().ToString());
        Assert.Contains("WHERE name LIKE @wrapNameEndsWith ESCAPE '!'", text);
        Assert.Contains("var wrapNameEndsWith = \"%\" + NullcoDbParameter.EscapeLike(name);", text);
    }

    [Fact]
    public void Generator_derives_FindByNameContains_emits_wrap_local()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{ExtendedPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;
                public partial System.Collections.Generic.List<User> FindByNameContains(string name);
            }
            """;
        var result = RunGenerator(source);
        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = GeneratedText.SingleLine(tree.GetText().ToString());
        Assert.Contains("WHERE name LIKE @wrapNameContains ESCAPE '!'", text);
        Assert.Contains("var wrapNameContains = \"%\" + NullcoDbParameter.EscapeLike(name) + \"%\";", text);
    }

    [Fact]
    public void Generator_derives_CountByEmailIsNotNull_returns_int()
    {
        // Count<By> は entity 解決に sibling 推測を使うため、 同 class 内に entity を返す
        // partial method を 1 つ用意する (= 既存 v2.3-E と同じ書き方)。
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{ExtendedPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;
                public partial User? FindById(int id);
                public partial int CountByEmailIsNotNull();
            }
            """;
        var result = RunGenerator(source);
        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = GeneratedText.SingleLine(tree.GetText().ToString());
        Assert.Contains("SELECT COUNT(*) FROM users WHERE email IS NOT NULL", text);
    }

    [Fact]
    public void Generator_derives_DeleteByDeletedAtIsNotNull()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{ExtendedPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;
                public partial User? FindById(int id);
                public partial int DeleteByDeletedAtIsNotNull();
            }
            """;
        var result = RunGenerator(source);
        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = GeneratedText.SingleLine(tree.GetText().ToString());
        Assert.Contains("DELETE FROM users WHERE deleted_at IS NOT NULL", text);
    }

    // ============================================================================
    // v3.2 PR#11: Update verb / Multi-key OrderBy / Page<T>×Derivation 連動
    // ============================================================================

    [Fact]
    public void Generator_derives_UpdateEmailById_emits_UPDATE_SET_WHERE_and_ExecuteNonQuery()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;
                public partial User? FindById(int id);
                public partial int UpdateEmailById(int id, string email);
            }
            """;
        var result = RunGenerator(source);
        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = GeneratedText.SingleLine(tree.GetText().ToString());
        Assert.Contains("UPDATE users SET email = @email WHERE id = @id", text);
        // Update は ExecuteNonQuery 経路 (rowcount return)
        Assert.Contains("ExecuteNonQuery", text);
    }

    [Fact]
    public void Generator_derives_UpdateEmailById_async_emits_Task_int_and_ExecuteNonQueryAsync()
    {
        var source = $$"""
            using System.Data.Common;
            using System.Threading;
            using System.Threading.Tasks;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;
                public partial User? FindById(int id);
                public partial Task<int> UpdateEmailById(int id, string email, CancellationToken cancellationToken = default);
            }
            """;
        var result = RunGenerator(source);
        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = GeneratedText.SingleLine(tree.GetText().ToString());
        Assert.Contains("UPDATE users SET email = @email WHERE id = @id", text);
        Assert.Contains("ExecuteNonQueryAsync", text);
    }

    [Fact]
    public void Generator_derives_FindByStatusOrderByCreatedAtDescThenByName_emits_multikey_orderby()
    {
        // entity に CreatedAt が必要 → ExtendedPoco を使用
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{ExtendedPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;
                public partial System.Collections.Generic.List<User> FindByEmailOrderByIdDescThenByName(string email);
            }
            """;
        var result = RunGenerator(source);
        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = GeneratedText.SingleLine(tree.GetText().ToString());
        Assert.Contains("ORDER BY id DESC, name ASC", text);
    }

    // ---- Page<T> × Derivation ----

    [Fact]
    public void Generator_derives_PageFindByEmail_emits_COUNT_and_SELECT_with_LIMIT_OFFSET()
    {
        // Page<User> FindByEmail(string email, int pageSize, int pageIndex)
        // → COUNT(*) FROM users WHERE email = @email
        // → SELECT ... FROM users WHERE email = @email LIMIT @pageSize OFFSET ...
        var source = $$"""
            using System.Data.Common;
            using Nullco;
            using Nullco.Abstractions;

            {{ExtendedPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;
                public partial Page<User> FindByEmail(string email, int pageSize, int pageIndex);
            }
            """;
        var result = RunGenerator(source);
        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = GeneratedText.SingleLine(tree.GetText().ToString());
        // COUNT クエリと SELECT クエリの両方が emit されること
        Assert.Contains("SELECT COUNT(*) FROM (SELECT", text);
        Assert.Contains("WHERE email = @email", text);
        // LIMIT/OFFSET の動的構築 (dialect 固有のメンバー)
        Assert.Contains("@nullco_limit", text);
        Assert.Contains("@nullco_offset", text);
        Assert.Contains("Page<", text);
    }

    [Fact]
    public void Generator_derives_PageFindByStatus_no_NLC005_for_pageSize_pageIndex()
    {
        // pageSize / pageIndex は magic args として認識され、 NLC005 (unused parameter) が出ないこと
        var source = $$"""
            using System.Data.Common;
            using Nullco;
            using Nullco.Abstractions;

            {{ExtendedPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;
                public partial Page<User> FindByEmail(string email, int pageSize, int pageIndex);
            }
            """;
        var result = RunGenerator(source);
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "NLC005");
    }

    [Fact]
    public void Generator_derives_PageFindByEmail_with_SqlServer_dialect_emits_at_prefix_and_OFFSET_FETCH()
    {
        // dialect-aware derivation の検証: [NullcoDialect("SqlServer")] を class に付与すると
        // @ prefix (SqlServer のパラメータ prefix) と OFFSET...ROWS / FETCH NEXT...ROWS が出ること。
        // v3.2 PR#12: column / table 名は SqlServer の [bracket] quote 形式で emit される。
        var source = $$"""
            using System.Data.Common;
            using Nullco;
            using Nullco.Abstractions;

            {{ExtendedPoco}}

            [NullcoDialect("SqlServer")]
            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;
                public partial Page<User> FindByEmailOrderById(string email, int pageSize, int pageIndex);
            }
            """;
        var result = RunGenerator(source);
        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = GeneratedText.SingleLine(tree.GetText().ToString());
        // SqlServer は @ prefix、 column 名は [bracket] quote
        Assert.Contains("WHERE [email] = @email", text);
        Assert.Contains("ORDER BY [id] ASC", text);
        // SqlServer の OFFSET / FETCH 構文 (FormatLimitClause)
        Assert.Contains("OFFSET", text);
        Assert.Contains("FETCH NEXT", text);
    }

    [Fact]
    public void Generator_derives_PageFindByEmail_with_PostgreSql_dialect_emits_colon_prefix()
    {
        // v3.2 PR#12: column / table 名は PostgreSql の "double-quote" 形式で emit される。
        var source = $$"""
            using System.Data.Common;
            using Nullco;
            using Nullco.Abstractions;

            {{ExtendedPoco}}

            [NullcoDialect("PostgreSql")]
            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;
                public partial Page<User> FindByEmailOrderById(string email, int pageSize, int pageIndex);
            }
            """;
        var result = RunGenerator(source);
        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = GeneratedText.SingleLine(tree.GetText().ToString());
        // PostgreSql は : prefix、 column 名は "double-quote" 形式。
        Assert.Contains("WHERE \"email\" = :email", text);
    }

    [Fact]
    public void Generator_derives_PageFindByStatusOrderById_emits_ORDER_BY_inside_SELECT()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;
            using Nullco.Abstractions;

            {{ExtendedPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;
                public partial Page<User> FindByEmailOrderById(string email, int pageSize, int pageIndex);
            }
            """;
        var result = RunGenerator(source);
        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = GeneratedText.SingleLine(tree.GetText().ToString());
        Assert.Contains("ORDER BY id ASC", text);
    }

    [Fact]
    public void Generator_no_NLC005_on_StartsWith_source_param()
    {
        // wrap source パラメータ (name) は SQL に出現しないが、 wrap parameter として消費される。
        // NLC005 (parameter unused) を発火させないこと。
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{ExtendedPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;
                public partial System.Collections.Generic.List<User> FindByNameStartsWith(string name);
            }
            """;
        var result = RunGenerator(source);
        // 診断にNLC005 が含まれないこと
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "NLC005");
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "NLC004");
    }
}
