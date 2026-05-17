// v3.0 H-13: netstandard2.0 / net48 で record の init-only setter (init accessor) を
// 有効にするための polyfill。 BCL に同名型がある net5.0 以降では `#if` ガードで除外。
// 公開範囲は internal とし、 ユーザー側で再定義されていても ambiguous reference に
// ならないよう配慮する (Nullco.Abstractions 内部の record/Page<T> 用途のみ)。

#if !NET5_0_OR_GREATER

namespace System.Runtime.CompilerServices;

internal static class IsExternalInit
{
}

#endif
