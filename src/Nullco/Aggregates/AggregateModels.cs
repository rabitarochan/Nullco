using System;
using Nullco.Models;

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
    // constructor 引数の順に並べた Properties の index
    EquatableArray<int> ConstructorProperties,
    EquatableArray<PropertyModel> Properties);

/// <summary>interface のメンバーを <c>Aggregates</c> の同名メソッドへ委譲する 1 行。</summary>
internal sealed record ForwardedMethodModel(string Signature, string Call);

/// <summary>メソッド名から組み立てた query method。 <paramref name="Projection"/> があれば DTO に読む。</summary>
internal sealed record DerivedMethodModel(string Signature, string Body, ProjectionModel? Projection);

internal sealed record ProjectionModel(
    string TypeFullName,
    EquatableArray<string> Paths,
    EquatableArray<ValueTypeModel> Values,
    int ConstructorArgumentCount,
    EquatableArray<string> MemberNames);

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
    EquatableArray<DiagnosticInfo> Diagnostics);
