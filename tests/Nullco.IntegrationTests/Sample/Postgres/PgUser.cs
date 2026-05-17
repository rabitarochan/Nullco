using Nullco;

namespace Nullco.IntegrationTests.Sample.Postgres;

/// <summary>
/// v3.3 PR#18 H-15: Postgres 実 DB 用 User Entity。
/// PostgreSQL の snake_case 規約に合わせ <c>users</c> table を参照する。
/// </summary>
[NullcoTable("users")]
public sealed record PgUser(int Id, string Name, string? Email);
