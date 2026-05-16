using System.Data.Common;
using Nullco;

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
    // NULL005 は csproj の NoWarn で抑制 (pageSize/pageIndex は SQL 非出現の magic 引数)。
    [NullcoQuery("SELECT id, title, status, category FROM articles ORDER BY id")]
    public partial Page<Article> Search(int pageSize, int pageIndex);

    [NullcoQuery("SELECT id, title, status, category FROM articles ORDER BY id")]
    public partial Page<Article> SearchAll();

    // --- v2.3-E: Query Derivation ---
    public partial Article? FindByTitle(string title);

    public partial System.Collections.Generic.List<Article> FindByStatusAndCategory(string status, string category);

    public partial int CountByStatus(string status);

    public partial int DeleteById(int id);

    public partial System.Collections.Generic.List<Article> FindByStatusOrderByIdDesc(string status);

    public partial System.Collections.Generic.List<Article> Top2ByStatus(string status);

    public partial Article? FirstByTitle(string title);
}
