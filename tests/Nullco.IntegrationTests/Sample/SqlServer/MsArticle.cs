using Nullco;

namespace Nullco.IntegrationTests.Sample.SqlServer;

/// <summary>
/// v3.3 PR#18 H-15: SqlServer 実 DB 用 Article Entity。
/// </summary>
[NullcoTable("articles")]
public sealed record MsArticle(int Id, string Title, string Status, string Category);
