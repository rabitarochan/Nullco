namespace Nullco.Models;

// v3.3 PR#16 H-10: Repository 内の接続メンバー解析結果。
// - DefaultMemberName : 引数なし [NullcoConnection] (または単独 DbConnection メンバー) が解決された default 接続。 名前は CLR メンバー名。
// - Named             : [NullcoConnection("name")] 形式の named 接続 (Repository 内に 0 個以上)。
// - 各メンバーが Func<DbConnection> factory か否かは <see cref="ConnectionMember.IsFactory"/> で示される。
// 既存挙動互換: named が無い (= default 1 個のみ) ケースでは <see cref="MemberName"/> / <see cref="MemberKind"/>
// に default メンバーの情報をそのまま入れる (v3.2 までの呼び出し側コードがそのまま動く)。
internal readonly record struct ConnectionResolution(
    string MemberName,
    string MemberKind,
    DiagnosticInfo? Diagnostic,
    bool IsFactory = false,
    string? DefaultMemberName = null,
    EquatableArray<ConnectionMember> Named = default);

// v3.3 PR#16 H-10: 1 メンバー分の接続情報。 ConnectionMemberName は CLR field/property 名、
// IsFactory は型が Func<DbConnection> (sync factory) かどうか。
internal readonly record struct ConnectionMember(
    string Name,
    string MemberName,
    string MemberKind,
    bool IsFactory);
