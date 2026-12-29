using Nullco.Models;

namespace Nullco.Transactions.Generator;

/// <summary><c>[NullcoTransactional]</c> のメソッドを持つ class 1 つ。 <see cref="Diagnostics"/> があれば、 コードは生成しない。</summary>
/// <param name="Name">生成する class の名前から <c>Transactional</c> を除いたもの。</param>
/// <param name="Type">包む class。</param>
/// <param name="Accessibility"><c>public</c> か <c>internal</c>。</param>
/// <param name="Inner">包む class の instance を持つ field。</param>
/// <param name="HasInjection">Microsoft.Extensions.DependencyInjection を参照しているか。</param>
internal sealed record TransactionalClassModel(
    string Namespace,
    string Name,
    string Type,
    string Accessibility,
    ReservedNames? ReservedNames,
    string Inner,
    string Manager,
    bool HasInjection,
    EquatableArray<string> Interfaces,
    EquatableArray<TransactionalMember> Members,
    EquatableArray<DiagnosticInfo> Diagnostics);

/// <summary>interface のメンバー 1 つ。</summary>
/// <param name="Declaration">transaction の無いメンバーなら宣言の全体。 あるなら本体を除いた宣言。</param>
internal sealed record TransactionalMember(string Declaration, TransactionalCall? Transaction);

/// <param name="Call">包む class の呼び出し。 await は含まない。</param>
/// <param name="ResultType">返す値の型。 Task なら中の型。 値を返さなければ null。</param>
internal sealed record TransactionalCall(
    string Call,
    bool IsAsync,
    string? ResultType,
    string? CancellationToken,
    EquatableArray<string> NoRollbackFor,
    EquatableArray<string> UsedNames);
