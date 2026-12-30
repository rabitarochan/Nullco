using System;

namespace Nullco.Transactions;

/// <summary>
/// 参加した処理が失敗した transaction で、 commit するか SQL を続けようとした。 transaction は rollback される。
/// 内側の失敗を握りつぶした呼び出し側が、 commit できたと誤解しないように投げる。
/// </summary>
public sealed class TransactionRolledBackException(string message) : Exception(message);
