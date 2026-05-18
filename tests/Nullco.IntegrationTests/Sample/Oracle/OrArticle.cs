using Nullco;

namespace Nullco.IntegrationTests.Sample.Oracle;

/// <summary>
/// v3.4 追加: Oracle 実 DB 用 Article Entity。 動的 ORDER BY / Page / Derivation の検証で使う。
/// <para>
/// Oracle dialect は <c>QuoteIdentifier</c> で identifier を double-quote する仕様 (case-preserving)。
/// fixture は <c>CREATE TABLE articles</c> (unquoted) で作成しており、 Oracle は unquoted identifier を
/// 大文字に正規化するため内部表名は <c>ARTICLES</c>。 derivation 経路は <c>"articles"</c> と quote-ed
/// で参照しようとして case mismatch (ORA-00942) になるため、 ここで <c>[NullcoTable]</c> を
/// <c>"ARTICLES"</c> (大文字) で指定し、 quote-ed でも <c>"ARTICLES" = ARTICLES</c> で一致させる。
/// 同様に column 名も大文字で指定する必要があるが、 EntityShapeAnalyzer は ColumnName を SnakeCase
/// (小文字) で組むため derivation が <c>"id"</c> で emit してしまう。 対応: 各 column に
/// <c>[NullcoColumn]</c> で大文字 column 名を明示する。
/// </para>
/// </summary>
[NullcoTable("ARTICLES")]
public sealed record OrArticle(
    [property: NullcoColumn("ID")] int Id,
    [property: NullcoColumn("TITLE")] string Title,
    [property: NullcoColumn("STATUS")] string Status,
    [property: NullcoColumn("CATEGORY")] string Category);
