using Nullco;

namespace Nullco.IntegrationTests.Sample.Oracle;

/// <summary>
/// v3.4 追加: Oracle 実 DB 用 Article Entity。 動的 ORDER BY / Page / Derivation の検証で使う。
/// </summary>
[NullcoTable("articles")]
public sealed record OrArticle(int Id, string Title, string Status, string Category);
