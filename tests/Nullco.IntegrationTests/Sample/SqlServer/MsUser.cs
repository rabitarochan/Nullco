using Nullco;

namespace Nullco.IntegrationTests.Sample.SqlServer;

/// <summary>
/// v3.3 PR#18 H-15: SqlServer 実 DB 用 User Entity。
/// </summary>
[NullcoTable("users")]
public sealed record MsUser(int Id, string Name, string? Email);
