using System;
using Nullco.Models;
using Nullco.Parsing;

namespace Nullco.Aggregates;

/// <summary>実行時の <c>Nullco.Abstractions.ColumnRole</c> と同じ値。 生成コードには数値ではなく名前で出力する。</summary>
[Flags]
internal enum ColumnRole
{
    None = 0,
    Id = 1,
    Version = 2,
    ReadOnly = 4,
    InsertOnly = 8,
    CreatedDate = 16,
    LastModifiedDate = 32,
    CreatedBy = 64,
    LastModifiedBy = 128,
}

internal enum PropertyKind
{
    Column,
    Embedded,
    Child,
}

/// <summary>値を設定する方法。</summary>
internal enum AssignMode
{
    None,

    /// <summary>setter に代入する。</summary>
    Set,

    /// <summary>record の <c>with</c> 式で複製する。</summary>
    With,

    /// <summary>既存のコレクションの中身を入れ替える。</summary>
    Refill,
}

internal enum ChildKind
{
    Single,
    List,
    Array,
    Set,

    /// <summary>ICollection など、 順序を保証しない List。</summary>
    Bag,
    Map,
}

/// <summary>DB の 1 列に対応する値の型。 <paramref name="ReferenceTypeName"/> は AggregateReference の場合だけ非 null。</summary>
internal sealed record ValueTypeModel(
    string TypeFullName,
    bool IsNullable,
    bool IsEnum,
    string? EnumUnderlyingTypeFullName,
    string? ReferenceTypeName = null);

internal sealed record PropertyModel(
    string Name,
    string TypeName,
    PropertyKind Kind,
    bool IsNullable,
    bool InInitializer,
    AssignMode Assign,
    // Column
    ValueTypeModel? Value = null,
    string? ExplicitColumnName = null,
    ColumnRole Role = ColumnRole.None,
    string? Sequence = null,
    // Embedded / Child
    EntityModel? Nested = null,
    string Prefix = "",
    bool IsValueType = false,
    ChildKind ChildKind = ChildKind.Single,
    ValueTypeModel? Key = null,
    string? IdColumn = null,
    string? KeyColumn = null);

internal sealed record EntityModel(
    string TypeFullName,
    string ClassName,
    string? Schema,
    string? ExplicitTableName,
    // constructor 引数の順に並べた Properties の index と、 引数の名前
    EquatableArray<int> ConstructorProperties,
    EquatableArray<string> ConstructorParameterNames,
    EquatableArray<PropertyModel> Properties);

/// <summary>interface のメンバーを <c>Aggregates</c> の同名メソッドへ委譲する 1 行。</summary>
internal sealed record ForwardedMethodModel(string Signature, string Call);

/// <summary>実行時の <c>Nullco.Abstractions.LockMode</c> と同じ値。</summary>
internal enum LockMode
{
    None,
    PessimisticRead,
    PessimisticWrite,
}

internal enum DerivedVerb
{
    Find,
    Count,
    Exists,
    Delete,
}

/// <summary>query method が返す値の形。</summary>
internal enum ResultShape
{
    /// <summary>1 件。 無ければ <c>null</c>。</summary>
    Single,

    /// <summary>1 件。 無ければ例外。</summary>
    RequiredSingle,
    List,
    Array,
    Page,
    Slice,
    Stream,
    Void,
    Bool,
    Int,
    Long,
}

/// <summary>述語に渡す引数。 <paramref name="ElementTypeName"/> は IN 句の要素の型。</summary>
internal sealed record DerivedArgument(string Name, bool IsNullable, string? ElementTypeName);

/// <summary>述語 1 つ。 <paramref name="StartsGroup"/> なら、 直前の述語と OR でつながる。</summary>
internal sealed record DerivedPredicate(
    string Path,
    DerivedPredicateOperator Operator,
    bool IgnoreCase,
    bool StartsGroup,
    EquatableArray<DerivedArgument> Arguments);

internal sealed record DerivedOrder(string Path, bool IsDescending);

/// <summary>メソッド名から組み立てた query method。 <paramref name="Failure"/> があれば、 例外を投げるだけの実装を出力する。</summary>
internal sealed record DerivedMethodModel(
    string Name,
    string Signature,
    EquatableArray<string> ParameterNames,
    string? Failure,
    DerivedVerb Verb = DerivedVerb.Find,
    ResultShape Shape = ResultShape.Void,
    bool IsAsync = false,
    bool IsDistinct = false,
    int? Limit = null,
    LockMode Lock = LockMode.None,
    EquatableArray<DerivedPredicate> Predicates = default,
    EquatableArray<DerivedOrder> Orders = default,
    // 引数の名前
    string? SortParameter = null,
    string? PageParameter = null,
    string? LimitParameter = null,
    string? CancellationToken = null,
    // DTO に読む場合
    ProjectionModel? Projection = null);

/// <param name="Paths">SELECT する列。 <see cref="ProjectionMemberModel.Column"/> はこの並びの番号を指す。</param>
internal sealed record ProjectionModel(EquatableArray<string> Paths, ProjectionTypeModel Root);

/// <summary>projection で組み立てる型。 埋め込みを入れ子で読む場合は、 メンバーが別の <see cref="ProjectionTypeModel"/> を持つ。</summary>
/// <param name="Implementation">型が interface のとき、 代わりに生成する record。</param>
internal sealed record ProjectionTypeModel(
    string TypeFullName,
    int ConstructorArgumentCount,
    EquatableArray<ProjectionMemberModel> Members,
    ProjectionImplementationModel? Implementation = null);

/// <summary>1 つの列を読むメンバー、 または埋め込みを入れ子で読むメンバー。</summary>
/// <param name="NullColumns">埋め込みが null になりうるとき、 すべて NULL なら null とみなす列。</param>
internal sealed record ProjectionMemberModel(
    string Name,
    string TypeName,
    int Column = -1,
    ValueTypeModel? Value = null,
    ProjectionTypeModel? Nested = null,
    EquatableArray<int> NullColumns = default);

internal sealed record AggregateRepositoryModel(
    string Namespace,
    string ClassName,
    string TypeKeyword,
    string? DialectName,
    string ConnectionMemberName,
    bool IsConnectionFactory,
    string? ContextMemberName,
    string? LoggerMemberName,
    string IdTypeName,
    EntityModel? Root,
    EquatableArray<ForwardedMethodModel> Forwarded,
    EquatableArray<DerivedMethodModel> Derived,
    EquatableArray<DiagnosticInfo> Diagnostics,
    ReservedNames? ReservedNames);
