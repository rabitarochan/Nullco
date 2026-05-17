// Nullco v3.0 (H-7): ユーザー定義型を Nullco generator が出力するパラメータ/Reader 経路に注入するための
// public interface。 実装型は zero-arg public ctor 必須 (Generator がシングルトン化して呼び出すため)。
// MetadataReferenceScanner (D-5) で発見し、 該当 T のパラメータ binding / Reader mapping を
// `new global::Namespace.MyHandler().Set(p, value)` / `.Get(reader, ordinal)` に差し替える。

namespace Nullco.Abstractions;

public interface INullcoTypeHandler<T>
{
    global::System.Data.DbType TargetDbType { get; }
    void Set(global::System.Data.Common.DbParameter parameter, T value);
    T Get(global::System.Data.Common.DbDataReader reader, int ordinal);
}
