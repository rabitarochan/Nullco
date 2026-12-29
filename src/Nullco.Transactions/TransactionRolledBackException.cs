using System;

namespace Nullco.Transactions;

/// <summary>
/// commit しようとした transaction が、 参加した処理の失敗によって rollback された。
/// 内側の失敗を握りつぶした呼び出し側が、 commit できたと誤解しないように投げる。
/// </summary>
public sealed class TransactionRolledBackException(string message) : Exception(message);
