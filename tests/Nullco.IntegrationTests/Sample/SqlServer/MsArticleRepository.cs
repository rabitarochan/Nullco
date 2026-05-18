using System.Collections.Generic;
using System.Data.Common;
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
}
