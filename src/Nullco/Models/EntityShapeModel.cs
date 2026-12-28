namespace Nullco.Models;

internal enum EntityConstructionMode
{
    PositionalRecord,
    InitProperties,
    CtorAndProps,
    /// <summary>型ではなく値。 行の最初の列を読む。</summary>
    SingleValue,
}

internal readonly record struct EntityColumnBinding(
    string ColumnName,
    string MemberName,
    string MemberTypeFullName,
    bool IsNullable,
    string? ExplicitColumnName = null,
    bool IsEnum = false,
    // v3.0 N-1: enum の underlying 型名 (例: "byte" / "short" / "int" / "long" / "ushort" / "uint" / "ulong" / "sbyte")。
    // IsEnum=true の場合のみ有意。 Reader 経路で適切な GetByte/GetInt16/GetInt32/GetInt64 を選択するために使用。
    // IsEnum=false 時は空文字列 (default(string)) で意味なし。
    string? EnumUnderlyingTypeFullName = null,
    // constructor で受け取る列の引数名。 名前付き引数で渡し、 生成コードで列と引数の対応を読めるようにする。
    // null なら object initializer で設定する列か、 引数名が分からない列。
    string? ConstructorParameterName = null);

internal readonly record struct EntityShapeModel(
    string TypeFullName,
    EntityConstructionMode ConstructionMode,
    EquatableArray<EntityColumnBinding> Columns,
    string? TableName = null,
    // 型が projection の interface のとき、 代わりに生成して読み込む record。
    ProjectionImplementationModel? Implementation = null);
