using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Nullco;
using Nullco.Abstractions;

namespace Nullco.IntegrationTests.Sample.Oracle;

/// <summary>
/// v3.4 追加: Oracle 実 DB 経路の Query Derivation sample (inline と分離した derivation 専用 class)。
/// <para>
/// Postgres の <see cref="PgArticleDerivedRepository"/> と対称構造。
/// SqlServer <c>MsArticleRepository</c> と同じ method 名で揃え、 3 DB 対称な derivation カバレッジを確保する。
/// </para>
/// <para>
/// Oracle 固有事情 (本 sample で考慮済):
/// 1. <c>OracleCommand</c> は CommandType.Text 既定で <c>BindByName=false</c> (positional binding)。
///    derivation が emit する <c>UPDATE "ARTICLES" SET "STATUS" = :status WHERE "ID" = :id</c>
///    の placeholder 出現順 (<c>:status, :id</c>) と method 引数順を揃えるため、
///    Update verb は <c>(string status, int id)</c> 順で記述する。
///    OracleConfiguration.BindByName=true で named bind に切替える案は既存 SP テスト
///    (CommandType.StoredProcedure 経路) に regression するため取らない。
/// 2. table / column 名は dialect が <c>"identifier"</c> と double-quote で emit する。
///    Oracle は quoted identifier を case-sensitive 扱いするため、 fixture の unquoted CREATE
///    (= 大文字正規化) と一致させるべく entity 側で <c>[NullcoTable("ARTICLES")]</c> と
///    <c>[NullcoColumn("ID")]</c> を大文字明示している (OrArticle.cs 参照)。
/// 3. Page&lt;T&gt; × Derivation: COUNT-wrap が <c>... ) AS __nullco_count_q</c> を emit すると
///    Oracle は subquery alias の前に AS を許容しないため ORA-03048 になる。
///    v3.4 hotfix-A で <see cref="Nullco.Dialects.IDialect.SubqueryAliasUsesAs"/> を導入し、
///    Oracle のみ <c>... ) __nullco_count_q</c> (AS なし) を emit するようにして解決済。
/// 4. StartsWith/EndsWith/Contains derivation: v3.4 hotfix-B で wrap parameter 命名を
///    旧 <c>__titleStartsWith</c> (underscore 始まり、 Oracle ORA-00911) から
///    <c>wrapTitleStartsWith</c> (letter 始まり、 camelCase) へ変更し Oracle 対応完了。
/// </para>
/// </summary>
[NullcoDialect("Oracle")]
public partial class OrArticleDerivedRepository
{
    private readonly DbConnection _connection;

    public OrArticleDerivedRepository(DbConnection connection) => _connection = connection;

    // ----- Query Derivation (SqlServer MsArticleRepository / Postgres PgArticleDerivedRepository と対称) -----

    // 単純 equality (Oracle ":" prefix を emit、 BindByName=true で名前 bind)
    public partial OrArticle? FindById(int id);

    // 単一 OrderBy
    public partial List<OrArticle> FindByStatusOrderById(string status);

    // multi-key OrderBy (PR#11)
    public partial List<OrArticle> FindByStatusOrderByCategoryAscThenByIdDesc(string status);

    // Between (PR#10、 引数順序で low/high を消費するため method 引数順は (low, high))
    public partial List<OrArticle> FindByIdBetween(int low, int high);

    // In + IN 句展開 (PR#10、 ParameterBinder の InClauseCollection 経由)
    public partial List<OrArticle> FindByStatusIn(IEnumerable<string> status);

    // StartsWith (C#-side wrap、 PR#10)
    public partial List<OrArticle> FindByTitleStartsWith(string title);

    // Update verb (PR#11、 SET <prop> By <PredicateProp>)
    // Oracle positional binding 対応のため、 method 引数順を SQL placeholder 順 (:status, :id) に
    // 合わせて (string status, int id) で記述する (CTO 軽微判断、 既存 inline 慣習と同じ)。
    public partial int UpdateStatusById(string status, int id);

    // Page<T> × Derivation: 既知の Oracle AS keyword 問題 (ORA-03048) のため emit はするが
    // 実行は別 PR まで skip 予定。 sample 自体は emit させて build を通す。
    public partial Page<OrArticle> FindByStatusOrderById(string status, int pageSize, int pageIndex);

    // --- v3.4 追加: async derived methods (Task<T> + CancellationToken カバレッジ、 3 DB 対称化) ---
    //
    // "~Async" suffix は parser を壊すため (報告参照) signature のみ async 化。 sync 版と同名の
    // overload + CancellationToken で区別。
    //
    // Oracle 固有: derived UpdateStatusById は SQL placeholder 出現順 (:status, :id) と
    // method 引数順を揃える (sync 版と同じ慣習)。 BindByName=false なる positional binding を保つため。

    public partial Task<OrArticle?> FindById(int id, CancellationToken ct);
    public partial Task<List<OrArticle>> FindByStatusOrderById(string status, CancellationToken ct);
    public partial Task<int> UpdateStatusById(string status, int id, CancellationToken ct);
    public partial Task<int> CountByStatus(string status, CancellationToken ct);
}
