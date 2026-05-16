namespace Nullco.Models;

internal enum EntityConstructionMode
{
    PositionalRecord,
    InitProperties,
    CtorAndProps,
}

internal readonly record struct EntityColumnBinding(
    string ColumnName,
    string MemberName,
    string MemberTypeFullName,
    bool IsNullable);

internal readonly record struct EntityShapeModel(
    string TypeFullName,
    EntityConstructionMode ConstructionMode,
    EquatableArray<EntityColumnBinding> Columns,
    string? TableName = null);
