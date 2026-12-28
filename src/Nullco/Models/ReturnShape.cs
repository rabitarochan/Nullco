namespace Nullco.Models;

internal enum ReturnShapeKind
{
    Unknown,
    Void,
    Task,
    Scalar,
    SingleEntity,
    Collection,
    AsyncEnumerable,
    NonQuery,
    PageOfEntity,
    // v3.2 PR#14: Stored Procedure 経路の複数 result set。
    // 戻り値が (IReadOnlyList<A>, IReadOnlyList<B>, ...) または Task<...> の場合に検出される。
    // 各 tuple 要素型は MultipleResultSetElementTypes に格納される。
    MultipleResultSetTuple,
}

internal readonly record struct ReturnShape(
    ReturnShapeKind Kind,
    string ElementType,
    bool IsAsync,
    bool IsNullable,
    bool IsCollection,
    // v3.2 PR#14: MultipleResultSetTuple の場合のみ意味を持つ。
    // 各要素は tuple 各要素の "IReadOnlyList<T>" の T (fully-qualified, no global::) 名。
    EquatableArray<string> MultipleResultSetElementTypes = default,
    // SingleEntity の型が、 null にならないと宣言されている。 nullable が無効な code では false。
    bool RequiresRow = false,
    // Scalar が enum のときの、 元になる整数型。 enum でなければ null。
    string? EnumUnderlyingTypeFullName = null)
{
    public ReturnShape(ReturnShapeKind Kind, string ElementType, bool IsAsync, bool IsNullable, bool IsCollection)
        : this(Kind, ElementType, IsAsync, IsNullable, IsCollection, EquatableArray<string>.Empty)
    {
    }
}
