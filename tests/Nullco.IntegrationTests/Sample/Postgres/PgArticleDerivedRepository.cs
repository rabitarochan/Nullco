using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Nullco;
using Nullco.Abstractions;

namespace Nullco.IntegrationTests.Sample.Postgres;

/// <summary>
/// v3.4 追加: PostgreSql 実 DB 経路の Query Derivation sample (inline と分離した derivation 専用 class)。
/// <para>
/// 既存 <see cref="PgArticleRepository"/> は inline <c>[NullcoQuery]</c> で同名 method を多数持つため、
/// derivation を同じ class に追加すると method 名衝突や derivation parser の prop 抽出失敗 (例:
/// "FindByIdDerived" を property として解釈しようとして失敗) が起きる。 そこで SqlServer の
/// <c>MsArticleRepository</c> と同じく「inline 衝突しない naming」 = SqlServer 既存 derived 6 件と
/// 同じ method 名で揃えた専用 class を切り分ける。
/// </para>
/// <para>
/// 実機検証ポイント: ":" prefix dialect (PostgreSql) で derivation が emit する SQL は
/// <c>SELECT "id", "title", ... FROM "articles" WHERE "id" = :id ORDER BY ...</c> 形式。
/// v3.4 PR#23 で SqlTokenizer が ":" / "$" / "::cast" を正しく扱うようになり NULL005 false-positive が
/// 解消されたため、 本 class はその後の derivation 動作確認用 sample として追加された。
/// </para>
/// </summary>
[NullcoDialect("PostgreSql")]
public partial class PgArticleDerivedRepository
{
    private readonly DbConnection _connection;

    public PgArticleDerivedRepository(DbConnection connection) => _connection = connection;

    // ----- Query Derivation (SqlServer MsArticleRepository と対称な method 名) -----

    // 単純 equality (Postgres ":" prefix を emit、 Npgsql は ":" / "@" 両対応で動作)
    public partial PgArticle? FindById(int id);

    // 単一 OrderBy
    public partial List<PgArticle> FindByStatusOrderById(string status);

    // multi-key OrderBy (PR#11)
    public partial List<PgArticle> FindByStatusOrderByCategoryAscThenByIdDesc(string status);

    // Between (PR#10、 引数順序で low/high を消費するため method 引数順は (low, high))
    public partial List<PgArticle> FindByIdBetween(int low, int high);

    // In + IN 句展開 (PR#10、 ParameterBinder の InClauseCollection 経由)
    public partial List<PgArticle> FindByStatusIn(IEnumerable<string> status);

    // StartsWith (C#-side wrap、 PR#10)
    public partial List<PgArticle> FindByTitleStartsWith(string title);

    // Update verb (PR#11、 SET <prop> By <PredicateProp>)
    public partial int UpdateStatusById(int id, string status);

    // Page<T> × Derivation (PR#11、 Postgres LIMIT/OFFSET 経路)
    // List 版 FindByStatusOrderById との overload (signature が異なるため C# として両立)
    public partial Page<PgArticle> FindByStatusOrderById(string status, int pageSize, int pageIndex);

    // --- v3.4 追加: async derived methods (Task<T> + CancellationToken カバレッジ、 SqlServer と対称) ---
    //
    // "~Async" suffix は parser を壊すため (報告参照) signature のみ async 化。 sync 版と同名の
    // overload を作り CancellationToken を加えて signature 区別する。 PostgreSql ":" prefix dialect で
    // async emit (await using / OpenAsync(ct) / ExecuteXxxAsync(ct)) を実機確認する目的。

    public partial Task<PgArticle?> FindById(int id, CancellationToken ct);
    public partial Task<List<PgArticle>> FindByStatusOrderById(string status, CancellationToken ct);
    public partial Task<int> UpdateStatusById(int id, string status, CancellationToken ct);
    public partial Task<int> CountByStatus(string status, CancellationToken ct);
}
