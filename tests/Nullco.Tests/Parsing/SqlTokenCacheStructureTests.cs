using System.Linq;
using System.Reflection;
using Nullco.Models;
using Nullco.Parsing;

namespace Nullco.Tests.Parsing;

/// <summary>
/// N-4: 同一 SQL に対する SqlTokenizer.Tokenize 多重走査を排除するため、 各 helper が
/// 「キャッシュ済の token 列 (IReadOnlyList&lt;SqlToken&gt;) を受け取るオーバーロード」を
/// 提供していることをコード構造として担保する。 incremental generator の cache 健全性のため
/// QueryMethodModel に SqlTokens (EquatableArray&lt;SqlToken&gt;) が組み込まれていることも検証する。
/// </summary>
public class SqlTokenCacheStructureTests : GeneratorTestBase
{
    [Fact]
    public void Pipeline_tokenizes_each_SQL_at_most_once_for_simple_query()
    {
        // ExpandSelectStar 不要 (列リスト指定済) + 命名規約 default → SQL 書き換えが発生しないので
        // 同一 SQL に対する Tokenize 呼び出しは parser 段の 1 回のみで完結するはず。
        // (リファクタ前は ParameterBinder / SqlRewriter / SelectProjectionAnalyzer 等が各々
        // 呼び出すため 4-5 回走査されていた負債を解消した検証。)
        // 並列テスト干渉を避けるため SQL 文字列はこのテスト専用にユニーク化する。
        const string uniqueSql = "SELECT id_n4_test, name_n4_test FROM users_n4_test WHERE id_n4_test = @id";
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            namespace Sample.N4Test;

            public sealed record N4User(int IdN4Test, string NameN4Test);

            public partial class N4UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("{{uniqueSql}}")]
                public partial N4User? FindById(int id);
            }
            """;

        SqlTokenizer.TestHook_ResetTokenizeCounts();
        var (driver, _) = RunGeneratorWithDiagnostics(source);
        // 生成が完了したことを確認
        Assert.Contains(driver.GeneratedTrees, t => t.FilePath.EndsWith("N4UserRepository.g.cs"));

        var calls = SqlTokenizer.TestHook_GetTokenizeCount(uniqueSql);
        // 1 メソッドの SQL について Tokenize は高々 1 回だけ呼ばれる
        Assert.True(calls <= 1,
            $"Expected at most 1 Tokenize call for a single static SQL, but got {calls}");
    }


    [Fact]
    public void ParameterBinder_Bind_has_token_list_overload()
    {
        var overload = typeof(ParameterBinder)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.Name == "Bind")
            .FirstOrDefault(m => m.GetParameters().Any(p => p.ParameterType == typeof(System.Collections.Generic.IReadOnlyList<SqlToken>)));

        Assert.NotNull(overload);
    }

    [Fact]
    public void SqlRewriter_Analyze_has_token_list_overload()
    {
        var overload = typeof(Nullco.Emit.SqlRewriter)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.Name == "Analyze")
            .FirstOrDefault(m => m.GetParameters().Any(p => p.ParameterType == typeof(System.Collections.Generic.IReadOnlyList<SqlToken>)));

        Assert.NotNull(overload);
    }

    [Fact]
    public void SelectProjectionAnalyzer_Analyze_has_token_list_overload()
    {
        var overload = typeof(SelectProjectionAnalyzer)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.Name == "Analyze")
            .FirstOrDefault(m => m.GetParameters().Any(p => p.ParameterType == typeof(System.Collections.Generic.IReadOnlyList<SqlToken>)));

        Assert.NotNull(overload);
    }

    [Fact]
    public void SelectProjectionAnalyzer_ExpandSelectStar_has_token_list_overload()
    {
        var overload = typeof(SelectProjectionAnalyzer)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.Name == "ExpandSelectStar")
            .FirstOrDefault(m => m.GetParameters().Any(p => p.ParameterType == typeof(System.Collections.Generic.IReadOnlyList<SqlToken>)));

        Assert.NotNull(overload);
    }

    [Fact]
    public void SqlTokenizer_StripTrailingOrderBy_has_token_list_overload()
    {
        var overload = typeof(SqlTokenizer)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.Name == "StripTrailingOrderBy")
            .FirstOrDefault(m => m.GetParameters().Any(p => p.ParameterType == typeof(System.Collections.Generic.IReadOnlyList<SqlToken>)));

        Assert.NotNull(overload);
    }

    [Fact]
    public void QueryMethodModel_carries_SqlTokens_for_cache_propagation()
    {
        // EquatableArray<SqlToken> として transform 境界を渡る (incremental generator cache 健全性)
        var prop = typeof(QueryMethodModel).GetProperty("SqlTokens");

        Assert.NotNull(prop);
        Assert.Equal(typeof(EquatableArray<SqlToken>), prop!.PropertyType);
    }

    [Fact]
    public void QueryMethodModel_SqlTokens_default_is_Empty()
    {
        // テスト fixture が SqlTokens を指定せずに QueryMethodModel を作れることを保証
        var model = new QueryMethodModel(
            MethodName: "X",
            Sql: string.Empty,
            ReturnShape: default,
            Entity: null,
            Parameters: EquatableArray<ParameterModel>.Empty,
            SignatureParameters: EquatableArray<MethodSignatureParameter>.Empty,
            CancellationTokenParamName: null,
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);

        Assert.Equal(0, model.SqlTokens.Length);
    }
}
