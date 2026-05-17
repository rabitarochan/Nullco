using System.Data.Common;
using Nullco;
using Nullco.Abstractions;

namespace Nullco.IntegrationTests.Sample;

[NullcoDialect("Sqlite")]
public partial class ArticleRepository
{
    private readonly DbConnection _connection;

    public ArticleRepository(DbConnection connection) => _connection = connection;

    [NullcoQuery("INSERT INTO articles (id, title, status, category) VALUES (@id, @title, @status, @category)")]
    public partial int Insert(Article article);

    // --- v2.3-B: Auto-SELECT (SELECT * を Entity Columns で展開) ---
    [NullcoQuery("SELECT * FROM articles WHERE id = @id")]
    public partial Article? FindByIdAuto(int id);

    // --- v2.3-C: 動的 ORDER BY (structural placeholder) ---
    [NullcoQuery("SELECT id, title, status, category FROM articles ORDER BY {@orderBy}")]
    public partial System.Collections.Generic.List<Article> ListOrdered(string orderBy);

    // --- v2.3-D: Page<T> 二段クエリ ---
    // pageSize / pageIndex は magic args として ParameterBinder が認識 (NULL005 非発火)。
    [NullcoQuery("SELECT id, title, status, category FROM articles ORDER BY id")]
    public partial Page<Article> Search(int pageSize, int pageIndex);

    [NullcoQuery("SELECT id, title, status, category FROM articles ORDER BY id")]
    public partial Page<Article> SearchAll();

    // --- Debt 2: Page<T> + 動的 ORDER BY (structural fragment) ---
    [NullcoQuery("SELECT id, title, status, category FROM articles ORDER BY {@orderBy}")]
    public partial Page<Article> SearchOrdered(string orderBy, int pageSize, int pageIndex);

    // --- Debt 2: Page<T> + IN clause expansion ---
    [NullcoQuery("SELECT id, title, status, category FROM articles WHERE status IN (@statuses) ORDER BY id")]
    public partial Page<Article> SearchInStatuses(System.Collections.Generic.IEnumerable<string> statuses, int pageSize, int pageIndex);

    // --- v2.3-E: Query Derivation ---
    public partial Article? FindByTitle(string title);

    public partial System.Collections.Generic.List<Article> FindByStatusAndCategory(string status, string category);

    public partial int CountByStatus(string status);

    public partial int DeleteById(int id);

    public partial System.Collections.Generic.List<Article> FindByStatusOrderByIdDesc(string status);

    public partial System.Collections.Generic.List<Article> Top2ByStatus(string status);

    public partial Article? FirstByTitle(string title);

    // --- v3.2 PR#10: Query Derivation 述語拡張 ---
    // Between / Like / In / IsNull / IsNotNull / Not / NotLike / NotIn / StartsWith / EndsWith / Contains
    // 既存 Article entity は id (int) / title / status / category を持つ。 Between は id を low/high で取る。

    public partial System.Collections.Generic.List<Article> FindByIdBetween(int low, int high);

    public partial System.Collections.Generic.List<Article> FindByTitleLike(string title);

    public partial System.Collections.Generic.List<Article> FindByStatusIn(System.Collections.Generic.IEnumerable<string> status);

    public partial System.Collections.Generic.List<Article> FindByStatusNotIn(System.Collections.Generic.IEnumerable<string> status);

    public partial System.Collections.Generic.List<Article> FindByStatusNot(string status);

    public partial System.Collections.Generic.List<Article> FindByTitleNotLike(string title);

    public partial System.Collections.Generic.List<Article> FindByTitleStartsWith(string title);

    public partial System.Collections.Generic.List<Article> FindByTitleEndsWith(string title);

    public partial System.Collections.Generic.List<Article> FindByTitleContains(string title);

    // --- v3.2 PR#11: Multi-key OrderBy (ThenBy) / Update verb / Page<T>×Derivation ---

    // Multi-key OrderBy: Status で絞り Category ASC, Id DESC で並べる
    public partial System.Collections.Generic.List<Article> FindByStatusOrderByCategoryAscThenByIdDesc(string status);

    // Update verb: single SET, single Equal predicate
    public partial int UpdateStatusById(int id, string status);

    public partial int UpdateTitleByCategory(string category, string title);

    // Page<T> × Derivation: pageSize/pageIndex magic args + COUNT/SELECT
    public partial Nullco.Abstractions.Page<Article> FindByStatusOrderById(string status, int pageSize, int pageIndex);
}
