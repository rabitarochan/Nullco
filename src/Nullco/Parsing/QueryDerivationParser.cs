using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Nullco.Dialects;
using Nullco.Models;
using Nullco.Naming;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NullcoDiagnostics = Nullco.Diagnostics.Diagnostics;

namespace Nullco.Parsing;

/// <summary>
/// 属性なし partial method を Repository class から拾い、 メソッド名から SQL を派生させる
/// (Query Derivation)。 既存 [NullcoQuery] / [NullcoQueryFile] と独立した SyntaxProvider 経由で動作する。
/// </summary>
internal static class QueryDerivationParser
{
    /// <summary>
    /// Repository class 候補の判定 (TypeDeclarationSyntax 単位)。
    /// 「partial class かつ、 (任意の属性なし partial method を持つ class) または (任意の Nullco 属性付き method を持つ class)」
    /// を候補とする。
    /// </summary>
    public static bool IsCandidateContainer(SyntaxNode node)
    {
        if (node is not TypeDeclarationSyntax decl)
        {
            return false;
        }
        if (decl is not (ClassDeclarationSyntax or RecordDeclarationSyntax))
        {
            return false;
        }
        foreach (var member in decl.Members)
        {
            if (member is MethodDeclarationSyntax method
                && method.Modifiers.Any(t => t.IsKind(SyntaxKind.PartialKeyword))
                && !HasAnyAttribute(method))
            {
                return true;
            }
        }
        return false;
    }

    private static bool HasAnyAttribute(MethodDeclarationSyntax method)
    {
        for (var i = 0; i < method.AttributeLists.Count; i++)
        {
            if (method.AttributeLists[i].Attributes.Count > 0)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 候補 class からメソッド名派生で組み立てた <see cref="RawQueryMethod"/> 列を返す。
    /// </summary>
    public static IReadOnlyList<RawQueryMethod> Parse(GeneratorSyntaxContext context, CancellationToken cancellationToken, NamingConventionKind namingKind = NamingConventionKind.SnakeCase)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (context.Node is not TypeDeclarationSyntax decl)
        {
            return System.Array.Empty<RawQueryMethod>();
        }
        if (context.SemanticModel.GetDeclaredSymbol(decl, cancellationToken) is not INamedTypeSymbol containingType)
        {
            return System.Array.Empty<RawQueryMethod>();
        }

        var compilation = context.SemanticModel.Compilation;
        var ns = containingType.ContainingNamespace is { IsGlobalNamespace: false } nsSym
            ? nsSym.ToDisplayString()
            : string.Empty;
        var dialectName = TryGetNullcoDialectName(containingType);

        var results = new List<RawQueryMethod>();
        for (var i = 0; i < decl.Members.Count; i++)
        {
            if (decl.Members[i] is not MethodDeclarationSyntax methodNode) continue;
            if (!methodNode.Modifiers.Any(t => t.IsKind(SyntaxKind.PartialKeyword))) continue;
            if (HasAnyAttribute(methodNode)) continue;

            if (context.SemanticModel.GetDeclaredSymbol(methodNode, cancellationToken) is not IMethodSymbol method) continue;
            var raw = TryBuildFromMethod(method, methodNode, containingType, compilation, ns, dialectName, namingKind, cancellationToken);
            if (raw is not null)
            {
                results.Add(raw.Value);
            }
        }
        return results;
    }

    private static RawQueryMethod? TryBuildFromMethod(
        IMethodSymbol method,
        MethodDeclarationSyntax methodNode,
        INamedTypeSymbol containingType,
        Compilation compilation,
        string ns,
        string? dialectName,
        NamingConventionKind namingKind,
        CancellationToken cancellationToken)
    {
        var location = LocationInfo.CreateFrom(methodNode) ?? default;
        var returnShape = ReturnShapeAnalyzer.Analyze(method.ReturnType, compilation);

        // entity 抽出: SingleEntity / Collection / Page / AsyncEnumerable のみ derivation 対象。
        // Scalar は Count のみ (戻り値 int/long が SELECT COUNT に対応) を許容するため、entity が無くても許可。
        EntityShapeModel? entity = null;
        string? entityClassName = null;
        if (returnShape.Kind is ReturnShapeKind.SingleEntity
            or ReturnShapeKind.Collection
            or ReturnShapeKind.AsyncEnumerable
            or ReturnShapeKind.PageOfEntity)
        {
            var entityType = UnwrapEntityType(method.ReturnType, returnShape, compilation);
            if (entityType is null)
            {
                return null;
            }
            entity = EntityShapeAnalyzer.Analyze(entityType, compilation, namingKind);
            entityClassName = entityType.Name;
        }

        // 戻り値が Scalar / Void / Task の場合は、 同じ Repository class が他の SingleEntity 系メソッドを持っているなら
        // そちらから推測したい … が、 シンプル化のため、 v2.3 では「entity が解決できないと derivation 不可」とする。
        // Count<By> / Delete<By> はクラス内の他メソッドの戻り値から entity 解決を試みる。
        if (entity is null)
        {
            entity = TryInferEntityFromSiblings(containingType, compilation, namingKind, out entityClassName);
            if (entity is null)
            {
                return null;
            }
        }

        var derived = MethodNameQueryParser.TryParse(
            methodName: method.Name,
            parameters: method.Parameters
                .Where(p => !IsCancellationToken(p, compilation) && !IsDbTransaction(p, compilation))
                .Select(p => new MethodNameQueryParser.MethodParam(p.Name, p.Type.ToDisplayString()))
                .ToArray(),
            entity: entity.Value,
            namingKind: namingKind,
            dialect: DefaultDialect.Instance,
            entityClassName: entityClassName ?? string.Empty,
            out var failureReason,
            out var hasRecognizedVerb);
        if (derived is null)
        {
            if (hasRecognizedVerb && failureReason is not null)
            {
                // verb は認識できたが parse 失敗 → ユーザーに NULL013 で理由を伝える。
                // この場合は RawQueryMethod を返さず、 代わりに 別経路で diagnostic を運ぶ必要があるが、
                // 既存パイプラインに合わせて Diagnostic 付きの空 (HasMethodLevelError=true) を返す。
                var derivLocation = LocationInfo.CreateFrom(methodNode) ?? default;
                var diag = new DiagnosticInfo(
                    NullcoDiagnostics.Null013QueryDerivationFailed,
                    derivLocation,
                    new EquatableArray<string>(new[] { method.Name, failureReason }));
                var emptyMethod = new QueryMethodModel(
                    MethodName: method.Name,
                    Sql: string.Empty,
                    ReturnShape: returnShape,
                    Entity: entity,
                    Parameters: EquatableArray<ParameterModel>.Empty,
                    SignatureParameters: EquatableArray<MethodSignatureParameter>.Empty,
                    CancellationTokenParamName: null,
                    TransactionParamName: null,
                    DialectTypeName: null,
                    Location: derivLocation);
                return new RawQueryMethod(
                    ContainingNamespace: ns,
                    ContainingClassName: containingType.Name,
                    ContainingAccessibility: containingType.DeclaredAccessibility.ToString().ToLowerInvariant(),
                    ContainingArity: containingType.Arity,
                    Method: emptyMethod,
                    BindDiagnostics: new EquatableArray<DiagnosticInfo>(new[] { diag }),
                    HasMethodLevelError: true,
                    ContainingDialectName: dialectName,
                    QueryFilePath: null);
            }
            return null;
        }

        var sql = derived.Value.Sql;

        // partial / parent partial チェック
        var preDiagnostics = new List<DiagnosticInfo>();
        if (!ContainingClassIsPartial(containingType))
        {
            var classLocation = containingType.Locations.FirstOrDefault();
            var classLocationInfo = classLocation is null ? (LocationInfo?)null : LocationInfo.CreateFrom(classLocation);
            preDiagnostics.Add(new DiagnosticInfo(
                NullcoDiagnostics.Null002ClassNotPartial,
                classLocationInfo,
                new EquatableArray<string>(new[] { containingType.ToDisplayString() })));
        }

        var bind = ParameterBinder.Bind(method, sql, compilation, cancellationToken, namingKind, isPageReturnShape: returnShape.Kind == ReturnShapeKind.PageOfEntity);

        var queryMethod = new QueryMethodModel(
            MethodName: method.Name,
            Sql: sql,
            ReturnShape: returnShape,
            Entity: entity,
            Parameters: bind.Parameters,
            SignatureParameters: bind.SignatureParameters,
            CancellationTokenParamName: bind.CancellationTokenParamName,
            TransactionParamName: bind.TransactionParamName,
            DialectTypeName: null,
            Location: location);

        var combined = MergeDiagnostics(preDiagnostics, bind.Diagnostics);
        var hasMethodLevelError = HasFatalMethodLevelDiagnostic(combined);

        return new RawQueryMethod(
            ContainingNamespace: ns,
            ContainingClassName: containingType.Name,
            ContainingAccessibility: containingType.DeclaredAccessibility.ToString().ToLowerInvariant(),
            ContainingArity: containingType.Arity,
            Method: queryMethod,
            BindDiagnostics: combined,
            HasMethodLevelError: hasMethodLevelError,
            ContainingDialectName: dialectName,
            QueryFilePath: null);
    }

    private static EntityShapeModel? TryInferEntityFromSiblings(INamedTypeSymbol containingType, Compilation compilation, NamingConventionKind namingKind, out string? entityClassName)
    {
        entityClassName = null;
        foreach (var member in containingType.GetMembers())
        {
            if (member is not IMethodSymbol m) continue;
            var shape = ReturnShapeAnalyzer.Analyze(m.ReturnType, compilation);
            if (shape.Kind is ReturnShapeKind.SingleEntity
                or ReturnShapeKind.Collection
                or ReturnShapeKind.AsyncEnumerable
                or ReturnShapeKind.PageOfEntity)
            {
                var et = UnwrapEntityType(m.ReturnType, shape, compilation);
                if (et is not null)
                {
                    entityClassName = et.Name;
                    return EntityShapeAnalyzer.Analyze(et, compilation, namingKind);
                }
            }
        }
        return null;
    }

    private static bool IsCancellationToken(IParameterSymbol p, Compilation compilation)
    {
        var ct = compilation.GetTypeByMetadataName(ParameterBinder.CancellationTokenMetadataName);
        return ct is not null && SymbolEqualityComparer.Default.Equals(p.Type, ct);
    }

    private static bool IsDbTransaction(IParameterSymbol p, Compilation compilation)
    {
        var tx = compilation.GetTypeByMetadataName(ParameterBinder.DbTransactionMetadataName);
        if (tx is null) return false;
        for (ITypeSymbol? current = p.Type; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, tx))
            {
                return true;
            }
        }
        return false;
    }

    private static ITypeSymbol? UnwrapEntityType(ITypeSymbol returnType, ReturnShape shape, Compilation compilation)
    {
        if (!string.IsNullOrEmpty(shape.ElementType))
        {
            var fromShape = compilation.GetTypeByMetadataName(shape.ElementType);
            if (fromShape is not null) return fromShape;
        }
        var taskT = compilation.GetTypeByMetadataName("System.Threading.Tasks.Task`1");
        var valueTaskT = compilation.GetTypeByMetadataName("System.Threading.Tasks.ValueTask`1");
        if (returnType is INamedTypeSymbol named && named.IsGenericType)
        {
            var def = named.OriginalDefinition;
            if ((taskT is not null && SymbolEqualityComparer.Default.Equals(def, taskT))
                || (valueTaskT is not null && SymbolEqualityComparer.Default.Equals(def, valueTaskT)))
            {
                return UnwrapElement(named.TypeArguments[0]);
            }
        }
        return UnwrapElement(returnType);
    }

    private static ITypeSymbol UnwrapElement(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named)
        {
            if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            {
                return named.TypeArguments[0];
            }
            if (named.IsGenericType && named.TypeArguments.Length == 1)
            {
                var defName = named.OriginalDefinition.ToDisplayString();
                if (defName is "System.Collections.Generic.List<T>"
                    or "System.Collections.Generic.IList<T>"
                    or "System.Collections.Generic.IEnumerable<T>"
                    or "System.Collections.Generic.IReadOnlyList<T>"
                    or "System.Collections.Generic.IReadOnlyCollection<T>"
                    or "System.Collections.Generic.ICollection<T>"
                    or "System.Collections.Generic.IAsyncEnumerable<T>"
                    or "Nullco.Page<T>")
                {
                    return named.TypeArguments[0].WithNullableAnnotation(NullableAnnotation.NotAnnotated);
                }
            }
        }
        return type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
    }

    private static bool ContainingClassIsPartial(INamedTypeSymbol type)
    {
        foreach (var declRef in type.DeclaringSyntaxReferences)
        {
            var node = declRef.GetSyntax();
            if (node is TypeDeclarationSyntax decl
                && decl.Modifiers.Any(t => t.IsKind(SyntaxKind.PartialKeyword)))
            {
                return true;
            }
        }
        return false;
    }

    private static string? TryGetNullcoDialectName(INamedTypeSymbol type)
    {
        foreach (var attr in type.GetAttributes())
        {
            var fullName = attr.AttributeClass?.ToDisplayString();
            if (fullName == QueryMethodParser.NullcoDialectAttributeMetadataName
                && attr.ConstructorArguments.Length > 0
                && attr.ConstructorArguments[0].Value is string name
                && !string.IsNullOrEmpty(name))
            {
                return name;
            }
        }
        return null;
    }

    private static EquatableArray<DiagnosticInfo> MergeDiagnostics(List<DiagnosticInfo> head, EquatableArray<DiagnosticInfo> tail)
    {
        if (head.Count == 0 && tail.Length == 0)
        {
            return EquatableArray<DiagnosticInfo>.Empty;
        }
        var merged = new List<DiagnosticInfo>(head.Count + tail.Length);
        merged.AddRange(head);
        for (var i = 0; i < tail.Length; i++)
        {
            merged.Add(tail[i]);
        }
        return new EquatableArray<DiagnosticInfo>(merged.ToArray());
    }

    private static bool HasFatalMethodLevelDiagnostic(EquatableArray<DiagnosticInfo> diags)
    {
        for (var i = 0; i < diags.Length; i++)
        {
            var id = diags[i].Descriptor.Id;
            if (id is "NULL001" or "NULL002" or "NULL006" or "NULL009")
            {
                return true;
            }
        }
        return false;
    }
}
