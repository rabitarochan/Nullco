using Nullco.Models;

namespace Nullco.Transactions.Generator;

/// <summary><c>[NullcoTransactional]</c> が付いたメソッド 1 つ。 <see cref="Diagnostics"/> があれば、 コードは生成しない。</summary>
/// <param name="TypeDeclarations">namespace の中の partial 宣言。 外側の型から順に並ぶ。</param>
/// <param name="Signature">実装側の宣言。</param>
/// <param name="Manager">DbTransactionManager を表す式。</param>
/// <param name="ResultType">返す値の型。 Task なら中の型。 値を返さなければ null。</param>
/// <param name="BodyCall">本体の呼び出し。 await は含まない。</param>
internal sealed record TransactionalMethodModel(
    string Namespace,
    string TypeName,
    EquatableArray<string> TypeDeclarations,
    ReservedNames? ReservedNames,
    string Signature,
    string Manager,
    string BodyCall,
    bool IsAsync,
    string? ResultType,
    string? CancellationToken,
    string Propagation,
    string IsolationLevel,
    EquatableArray<string> NoRollbackFor,
    EquatableArray<string> UsedNames,
    EquatableArray<DiagnosticInfo> Diagnostics);
