using Nullco;

namespace Nullco.IntegrationTests.Sample.Postgres;

/// <summary>
/// v3.3 PR#18 H-15: Postgres 実 DB 用 Article Entity。 動的 ORDER BY / Page / Derivation の検証で使う。
/// </summary>
[NullcoTable("articles")]
public sealed record PgArticle(int Id, string Title, string Status, string Category);
