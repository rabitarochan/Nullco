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

/// <summary>IN 句に渡す collection の要素。</summary>
/// <param name="TypeName">生成コードに書く型 (<c>global::</c> と nullable の <c>?</c> を含む)。</param>
/// <param name="TypeFullName">型の対応を引くための名前。 <c>Nullable&lt;T&gt;</c> は T にする。</param>
/// <param name="IsNullableValue"><c>Nullable&lt;T&gt;</c> か。</param>
internal readonly record struct CollectionElement(string TypeName, string TypeFullName, bool IsNullableValue);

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
    string? EnumUnderlyingTypeFullName = null,
    // Kind=InClauseCollection のときの要素の型。 IsEnum と EnumUnderlyingTypeFullName も要素について表す。
    CollectionElement? Element = null)
{
    public ParameterModel(string Name, string TypeFullName, ParameterKind Kind, bool IsNullable)
        : this(Name, TypeFullName, Kind, IsNullable, EquatableArray<PocoPropertyBinding>.Empty)
    {
    }
}
