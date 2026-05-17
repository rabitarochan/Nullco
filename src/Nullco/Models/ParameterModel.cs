namespace Nullco.Models;

internal enum ParameterKind
{
    Scalar,
    Poco,
    InClauseCollection,
    // v3.2 PR#14: [NullcoOutput] 付き System.Data.Common.DbParameter 派生型。
    // ParameterBindingEmitter は cmd.Parameters.Add(<param>) のみ emit する (ParameterName / Direction 等は caller 責務)。
    DbParameterRaw,
}

internal readonly record struct ParameterModel(
    string Name,
    string TypeFullName,
    ParameterKind Kind,
    bool IsNullable,
    EquatableArray<PocoPropertyBinding> ExpandedProperties,
    bool IsEnum = false,
    bool IsStructuralFragment = false,
    bool IsPageMagicArg = false,
    // v3.0 N-1: enum 引数の underlying 型名 ("byte"/"short"/"int"/"long" 等)。 IsEnum=true のとき有意。
    // ParameterBindingEmitter で DbParameter.Value への代入時に underlying へキャストして overflow を回避する。
    string? EnumUnderlyingTypeFullName = null)
{
    public ParameterModel(string Name, string TypeFullName, ParameterKind Kind, bool IsNullable)
        : this(Name, TypeFullName, Kind, IsNullable, EquatableArray<PocoPropertyBinding>.Empty)
    {
    }
}
