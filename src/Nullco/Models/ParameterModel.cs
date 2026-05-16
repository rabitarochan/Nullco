namespace Nullco.Models;

internal enum ParameterKind
{
    Scalar,
    Poco,
    InClauseCollection,
}

internal readonly record struct ParameterModel(
    string Name,
    string TypeFullName,
    ParameterKind Kind,
    bool IsNullable,
    EquatableArray<PocoPropertyBinding> ExpandedProperties,
    bool IsEnum = false,
    bool IsStructuralFragment = false,
    bool IsPageMagicArg = false)
{
    public ParameterModel(string Name, string TypeFullName, ParameterKind Kind, bool IsNullable)
        : this(Name, TypeFullName, Kind, IsNullable, EquatableArray<PocoPropertyBinding>.Empty)
    {
    }
}
