// Nullco v3.0: ABI 予約。 ユーザー定義の命名規約 interface contract を先に固定しておく。
// v3.0 時点では Generator 側の実装は未提供 (Generator はコンパイル時に entity property 名 → カラム名を
// 内蔵 5 種 SnakeCase/Preserve/CamelCase/PascalCase/UpperSnakeCase で確定するため、 ユーザー実装の Convert を
// 呼び出す経路を持たない)。 v3.2 の動的 SQL / runtime SQL 構築化と同時に実装統合予定。

namespace Nullco.Abstractions;

public interface INullcoNamingConvention
{
    string Convert(string name);
}
