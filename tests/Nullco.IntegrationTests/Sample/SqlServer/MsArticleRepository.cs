using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Nullco;
using Nullco.Abstractions;

namespace Nullco.IntegrationTests.Sample.SqlServer;

/// <summary>
/// v3.3 PR#18 H-15: SqlServer 実 DB 経路の Query Derivation / Page&lt;T&gt; / 述語拡張サンプル。
/// SqlServer dialect は <c>@</c> prefix なので Derivation 経路も full に動作確認できる
/// (Postgres は ":" prefix で warning 既存課題があるため inline で代用)。
/// </summary>
[NullcoDialect("SqlServer")]
public partial class MsArticleRepository
{
    private readonly DbConnection _connection;

    public MsArticleRepository(DbConnection connection) => _connection = connection;

    [NullcoQuery("INSERT INTO articles (id, title, status, category) VALUES (@id, @title, @status, @category)")]
    public partial int Insert(MsArticle article);

    // Auto-SELECT (v2.3-B)
    [NullcoQuery("SELECT * FROM articles WHERE id = @id")]
    public partial MsArticle? FindByIdAuto(int id);

    // Page<T> + ORDER BY (SqlServer は OFFSET/FETCH dialect)
    [NullcoQuery("SELECT id, title, status, category FROM articles ORDER BY id")]
    public partial Page<MsArticle> SearchAll(int pageSize, int pageIndex);

    // --- v3.4 追加: 単純 equality derived (Postgres / Oracle と対称、 既存 inline FindByIdAuto と独立) ---
    public partial MsArticle? FindById(int id);

    // --- v3.2 PR#10 述語拡張 (Derivation 経路) ---
    public partial List<MsArticle> FindByIdBetween(int low, int high);
    public partial List<MsArticle> FindByTitleLike(string title);
    public partial List<MsArticle> FindByStatusIn(IEnumerable<string> status);
    public partial List<MsArticle> FindByTitleStartsWith(string title);

    // --- v3.2 PR#11 multi-key OrderBy / Update verb ---
    public partial List<MsArticle> FindByStatusOrderByCategoryAscThenByIdDesc(string status);
    public partial int UpdateStatusById(int id, string status);

    // Page<T> × Derivation (SqlServer OFFSET/FETCH を実機で検証)
    public partial Page<MsArticle> FindByStatusOrderById(string status, int pageSize, int pageIndex);

    // --- v3.4 追加: async derived methods (Task<T> + CancellationToken カバレッジ) ---
    //
    // 重要 confirmation (CTO 報告事項):
    //   QueryDerivationParser.TryConsumeVerb は "Find"/"Get"/"Count"/"Delete"/"Update" などの先頭 verb
    //   しか剥がさないため、 method 名末尾の "Async" は predicate 解析に流れる (= verb parse を壊す)。
    //   sandbox の FindByNameLikeAsync が実際に NULL013 "no predicates parsed" を出していることで確認済。
    //   したがって本 sample の async 版は "~Async" suffix を付けず、 戻り型のみ Task<T> にする
    //   (既存 unit test QueryDerivationGeneratorTests:404 と同様の慣習)。
    //   sync 版と method 名が同じになるため、 CancellationToken 引数を加えて C# 上の overload を形成する。
    //   parser は CancellationToken を bind 対象から除外するので derivation も独立に成立する。

    // async single-entity (FindById sync と overload。 ct を追加して signature 区別)
    public partial Task<MsArticle?> FindById(int id, CancellationToken ct);

    // async collection + single-key OrderBy (sync 版なし、 純粋新規)
    public partial Task<List<MsArticle>> FindByStatusOrderById(string status, CancellationToken ct);

    // async Update verb → ExecuteNonQueryAsync 経路
    public partial Task<int> UpdateStatusById(int id, string status, CancellationToken ct);

    // async Count verb → ExecuteScalarAsync 経路 (Count は SELECT COUNT(*) を emit)
    public partial Task<int> CountByStatus(string status, CancellationToken ct);
}
