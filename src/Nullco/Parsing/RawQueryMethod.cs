using Nullco.Models;

namespace Nullco.Parsing;

internal readonly record struct RawQueryMethod(
    string ContainingNamespace,
    string ContainingClassName,
    string ContainingAccessibility,
    RepositoryTypeShape ContainingShape,
    QueryMethodModel Method,
    EquatableArray<DiagnosticInfo> BindDiagnostics,
    bool HasMethodLevelError,
    string? ContainingDialectName = null,
    string? QueryFilePath = null,
    // SELECT * を列の一覧へ展開する前の SQL。 展開しなかったなら null。
    string? UnexpandedSql = null,
    // メソッド名から SQL を組み立てるための入力。 命名規則と dialect が決まってから組み立て直す。
    DerivationSource? Derivation = null);

/// <summary>メソッド名からの SQL の組み立てに使う入力。 組み立てに成功したものだけに付く。</summary>
internal readonly record struct DerivationSource(
    EquatableArray<MethodNameQueryParser.MethodParam> Parameters,
    string EntityClassName,
    EntityShapeModel Entity);
