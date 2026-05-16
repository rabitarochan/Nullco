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
}

internal readonly record struct ReturnShape(
    ReturnShapeKind Kind,
    string ElementType,
    bool IsAsync,
    bool IsNullable,
    bool IsCollection);
