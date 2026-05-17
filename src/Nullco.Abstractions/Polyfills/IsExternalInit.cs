// netstandard2.0 で record の init-only setter を有効にするための polyfill。
// PR#4 (H-13) で TFM 拡張する際にあわせて整理する。

#if !NET5_0_OR_GREATER

namespace System.Runtime.CompilerServices;

internal static class IsExternalInit
{
}

#endif
