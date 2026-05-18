using System.Collections.Generic;
using System.Data.Common;
using Nullco;
using Nullco.Abstractions;

namespace Nullco.IntegrationTests.Sample.Oracle;

/// <summary>
/// v3.4 追加: Oracle 実 DB 経路の Article Repository sample。
/// <para>
/// Postgres / SqlServer Article repository と並列構成: 述語拡張 (Between / Like / In) / OrderBy /
/// Update / Page&lt;T&gt; を Oracle 12c+ の OFFSET ... ROWS FETCH NEXT ... ROWS ONLY 経路で検証する。
/// </para>
/// <para>
/// Derivation 経路 (FindByXxx の自動 SQL 生成) は Oracle 用に <c>:</c> prefix + <c>"id"</c>
/// quote-identifier を emit する (v3.1 PR#8 / v3.2 PR#12 で実装済)。 本 sample では Postgres と
/// 同様に inline で述語拡張・OrderBy を表現する。
/// </para>
/// </summary>
[NullcoDialect("Oracle")]
public partial class OrArticleRepository
{
    private readonly DbConnection _connection;

    public OrArticleRepository(DbConnection connection) => _connection = connection;

    [NullcoQuery("INSERT INTO articles (id, title, status, category) VALUES (:id, :title, :status, :category)")]
    public partial int Insert(OrArticle article);

    // Auto-SELECT (v2.3-B)
    [NullcoQuery("SELECT * FROM articles WHERE id = :id")]
    public partial OrArticle? FindByIdAuto(int id);

    // --- v3.2 PR#10 述語拡張 (inline、 Oracle 上で IN 展開 / LIKE wrap を検証) ---

    [NullcoQuery("SELECT id, title, status, category FROM articles WHERE id BETWEEN :low AND :high ORDER BY id")]
    public partial List<OrArticle> FindByIdBetween(int low, int high);

    [NullcoQuery("SELECT id, title, status, category FROM articles WHERE title LIKE :pattern ORDER BY id")]
    public partial List<OrArticle> FindByTitleLike(string pattern);

    [NullcoQuery("SELECT id, title, status, category FROM articles WHERE status IN (:statuses) ORDER BY id")]
    public partial List<OrArticle> FindByStatusIn(IEnumerable<string> statuses);

    // --- v3.2 PR#11 multi-key OrderBy ---
    [NullcoQuery("SELECT id, title, status, category FROM articles WHERE status = :status ORDER BY category ASC, id DESC")]
    public partial List<OrArticle> FindByStatusOrderedTwoKeys(string status);

    // Update 動詞 (inline、 positional binding に合わせ method 引数順を SQL placeholder 順に揃える)
    [NullcoQuery("UPDATE articles SET status = :status WHERE id = :id")]
    public partial int UpdateStatusById(string status, int id);

    // Oracle 12c+ OFFSET ... ROWS FETCH NEXT ... ROWS ONLY を inline で実機検証。
    // 仕様判断: 当初は Page&lt;T&gt; を使う想定だったが、 Nullco 既存の COUNT-wrap emit が
    // <c>... ) AS __nullco_count_q</c> を出力し Oracle が「subquery alias の前に AS 不可」で
    // ORA-03048 を返す。 generator 修正は scope 外 (PageEmitTests で AS を assert している
    // 既存 test 群が広範に影響するため)。 ここでは Page&lt;T&gt; の代わりに OFFSET/FETCH 構文を
    // inline で検証する (CTO 軽微判断、 軽微判断として報告事項に上げる)。
    [NullcoQuery(
@"SELECT id, title, status, category FROM articles WHERE status = :status
ORDER BY id
OFFSET :offset ROWS FETCH NEXT :pageSize ROWS ONLY")]
    public partial List<OrArticle> FindByStatusPaged(string status, int offset, int pageSize);
}
