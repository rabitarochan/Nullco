using Nullco;

namespace Nullco.IntegrationTests.Sample.Oracle;

/// <summary>
/// v3.4 追加: Oracle 実 DB 用 User Entity。
/// Oracle は quote 無し識別子を大文字に正規化するため、 fixture 側で <c>users</c>
/// (小文字) で CREATE TABLE すると内部では USERS / ID / NAME に正規化される。
/// <para>
/// inline <c>[NullcoQuery]</c> 経路は SQL リテラルに小文字 <c>users</c> をそのまま書けば
/// unquoted identifier として大文字正規化されるため動作するが、 derivation 経路は
/// dialect の <c>QuoteIdentifier</c> で <c>"users"</c> と double-quote 付きで emit するため
/// case-sensitive となり ORA-00942 (table not found) になる。
/// 対策: <c>[NullcoTable("USERS")]</c> + 各 column を <c>[NullcoColumn("ID")]</c> 等の
/// 大文字明示で記述し、 quoted でも実内部名 (大文字) と一致させる。
/// inline の <c>SELECT id, name FROM users</c> は依然 unquoted で動作 (case-insensitive)。
/// </para>
/// </summary>
[NullcoTable("USERS")]
public sealed record OrUser(
    [property: NullcoColumn("ID")] int Id,
    [property: NullcoColumn("NAME")] string Name,
    [property: NullcoColumn("EMAIL")] string? Email);
