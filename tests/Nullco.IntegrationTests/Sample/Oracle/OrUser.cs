using Nullco;

namespace Nullco.IntegrationTests.Sample.Oracle;

/// <summary>
/// v3.4 追加: Oracle 実 DB 用 User Entity。
/// Oracle は quote 無し識別子を大文字に正規化するため、 fixture 側で <c>users</c>
/// (小文字) で CREATE TABLE すると内部では USERS / ID / NAME に正規化される。
/// </summary>
[NullcoTable("users")]
public sealed record OrUser(int Id, string Name, string? Email);
