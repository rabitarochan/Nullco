namespace Nullco.Models;

internal readonly record struct PocoPropertyBinding(
    string SqlName,
    string AccessExpression,
    string TypeFullName,
    bool IsNullable,
    string PropertyName = "",
    bool IsEnum = false,
    string? EnumUnderlyingTypeFullName = null);
