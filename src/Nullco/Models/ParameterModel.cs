namespace Nullco.Models;

internal enum ParameterKind
{
    Scalar,
    Poco,
    InClauseCollection,
    CancellationToken,
    Transaction,
}

internal readonly record struct ParameterModel(
    string Name,
    string TypeFullName,
    ParameterKind Kind,
    bool IsNullable,
    EquatableArray<PocoPropertyBinding> ExpandedProperties)
{
    public ParameterModel(string Name, string TypeFullName, ParameterKind Kind, bool IsNullable)
        : this(Name, TypeFullName, Kind, IsNullable, EquatableArray<PocoPropertyBinding>.Empty)
    {
    }
}
