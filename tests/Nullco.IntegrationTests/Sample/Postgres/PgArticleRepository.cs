using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using Nullco;
using Nullco.Abstractions;

namespace Nullco.IntegrationTests.Sample.Postgres;

/// <summary>
/// v3.3 PR#18 H-15: PostgreSql 実 DB 経路の sample。
/// <para>
/// Derivation 経路は PostgreSql dialect (<c>:param</c> prefix) で動作するが、 IN 展開は inline 経路と同様。
/// 本 sample では Derivation は基本動詞 (FindBy / CountBy) のみで確認し、 PR#10/PR#11 の述語拡張は
/// inline <see cref="NullcoQueryAttribute"/> で網羅する (= ParameterBinder の IN 展開 / Like wrap を
/// 実 Postgres 上で検証)。
/// </para>
/// </summary>
[NullcoDialect("PostgreSql")]
public partial class PgArticleRepository
{
    private readonly DbConnection _connection;

    public PgArticleRepository(DbConnection connection) => _connection = connection;

    [NullcoQuery("INSERT INTO articles (id, title, status, category) VALUES (@id, @title, @status, @category)")]
    public partial int Insert(PgArticle article);

    // Auto-SELECT (v2.3-B): SELECT * を Entity Columns で展開
    [NullcoQuery("SELECT * FROM articles WHERE id = @id")]
    public partial PgArticle? FindByIdAuto(int id);

    // Page<T> 二段クエリ (Postgres dialect の LIMIT/OFFSET emit を検証)
    [NullcoQuery("SELECT id, title, status, category FROM articles ORDER BY id")]
    public partial Page<PgArticle> SearchAll(int pageSize, int pageIndex);

    // --- v3.2 PR#10 述語拡張 (inline で表現、 各 dialect の IN 展開 / LIKE wrap を実機で検証) ---

    [NullcoQuery("SELECT id, title, status, category FROM articles WHERE id BETWEEN @low AND @high ORDER BY id")]
    public partial List<PgArticle> FindByIdBetween(int low, int high);

    [NullcoQuery("SELECT id, title, status, category FROM articles WHERE title LIKE @pattern ORDER BY id")]
    public partial List<PgArticle> FindByTitleLike(string pattern);

    [NullcoQuery("SELECT id, title, status, category FROM articles WHERE status IN (@statuses) ORDER BY id")]
    public partial List<PgArticle> FindByStatusIn(IEnumerable<string> statuses);

    // --- v3.2 PR#11 multi-key OrderBy ---
    [NullcoQuery("SELECT id, title, status, category FROM articles WHERE status = @status ORDER BY category ASC, id DESC")]
    public partial List<PgArticle> FindByStatusOrderedTwoKeys(string status);

    // Update 動詞 (inline)
    [NullcoQuery("UPDATE articles SET status = @status WHERE id = @id")]
    public partial int UpdateStatusById(int id, string status);

    // Page<T> × WHERE
    [NullcoQuery("SELECT id, title, status, category FROM articles WHERE status = @status ORDER BY id")]
    public partial Page<PgArticle> PageByStatus(string status, int pageSize, int pageIndex);

    // 備考: v3.3 段階では Query Derivation 経路は dialect prefix が ":" になる Postgres 上で
    // ParameterBinder の "@" prefix 前提検査が NLC005 false-positive を出していたため見送り。
    // v3.4 PR#23 で SqlTokenizer が ":" / "$" / "::cast" 等を正しく扱うようになり解消。
    // v3.4 PR (本): inline と method 名衝突を回避するため、 derived 専用の sample は
    // 別 class <see cref="PgArticleDerivedRepository"/> に分離。

    // C# の式 (mixed prefix と cast、 IN 句の展開)
    [NullcoQuery("""
        SELECT id, title, status, category FROM articles
        WHERE status = @(status.Trim())::text AND category = :category
        {{if ids is { Count: > 0 }}} AND id IN (@(ids.Select(id => id + 1))) {{/if}}
        ORDER BY id
        """)]
    public partial List<PgArticle> FindNext(string status, string category, IReadOnlyList<int>? ids);
}
