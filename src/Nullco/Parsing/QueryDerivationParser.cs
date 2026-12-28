using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Nullco.Aggregates;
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
    /// Repository class candidate predicate (TypeDeclarationSyntax level).
    /// Delegates to <see cref="RepositoryCandidate.IsCandidateForDerivation"/>
    /// (partial class/record containing at least one partial method with no attributes).
    /// </summary>
    public static bool IsCandidateContainer(SyntaxNode node)
        => RepositoryCandidate.IsCandidateForDerivation(node);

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

        // v4: 集約 repository のメソッド名クエリは AggregateRepositoryParser が処理する
        if (AggregateSymbols.TryGetAggregate(containingType) is not null)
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
            if (RepositoryCandidate.HasAnyAttribute(methodNode)) continue;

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
        string? interfaceName = null;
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
            if (entity.Value.ConstructionMode == EntityConstructionMode.SingleValue)
            {
                // 値だけでは、 どの table を読むか分からない
                return null;
            }
            entityClassName = entityType.Name;
            if (entityType.TypeKind == TypeKind.Interface)
            {
                interfaceName = entityType.Name;
                entity = entity.Value with { Implementation = null };
            }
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

        // v3.1 PR#7: dialect-aware derivation。 ParameterPrefix / QuoteIdentifier 等を
        // 実 dialect から取得する (PostgreSql で ":userName"、 SqlServer で "@userName" を emit するため)。
        // 解決不能 (未登録名) の場合は安全側として DefaultDialect に fall-back する。
        var derivedDialect = DialectRegistry.Resolve(dialectName) ?? DefaultDialect.Instance;
        var derivationParameters = method.Parameters
                .Where(p => !IsCancellationToken(p, compilation) && !IsDbTransaction(p, compilation))
                .Where(p => returnShape.Kind != ReturnShapeKind.PageOfEntity || !ParameterBinder.IsPageArgument(p))
                .Select(p => new MethodNameQueryParser.MethodParam(p.Name, p.Type.ToDisplayString(), ParameterBinder.IsNullableParameter(p.Type)))
                .ToArray();
        var derived = MethodNameQueryParser.TryParse(
            methodName: method.Name,
            parameters: derivationParameters,
            entity: entity.Value,
            namingKind: namingKind,
            dialect: derivedDialect,
            entityClassName: entityClassName ?? string.Empty,
            out var failureReason,
            out var hasRecognizedVerb);
        if (interfaceName is not null)
        {
            derived = null;
            failureReason = "the interface '" + interfaceName + "' does not name a table; use an aggregate repository, or write the SQL with [NullcoQuery]";
        }
        if (derived is null)
        {
            if (hasRecognizedVerb && failureReason is not null)
            {
                // verb は認識できたが parse 失敗 → ユーザーに NLC013 を出しつつ、
                // partial method の stub 実装を emit して CS8795 を抑止する (v3.0 N-2)。
                var derivLocation = LocationInfo.CreateFrom(methodNode) ?? default;
                var diag = new DiagnosticInfo(
                    NullcoDiagnostics.Nlc013QueryDerivationFailed,
                    derivLocation,
                    new EquatableArray<string>(new[] { method.Name, failureReason }));
                var stubBind = ParameterBinder.Bind(method, sql: string.Empty, compilation, cancellationToken);
                var stubMethod = new QueryMethodModel(
                    MethodName: method.Name,
                    Sql: string.Empty,
                    ReturnShape: returnShape,
                    Entity: entity,
                    Parameters: stubBind.Parameters,
                    SignatureParameters: stubBind.SignatureParameters,
                    CancellationTokenParamName: stubBind.CancellationTokenParamName,
                    TransactionParamName: stubBind.TransactionParamName,
                    DialectTypeName: null,
                    Location: derivLocation,
                    DerivationFailureReason: failureReason);
                return new RawQueryMethod(
                    ContainingNamespace: ns,
                    ContainingClassName: containingType.Name,
                    ContainingAccessibility: containingType.DeclaredAccessibility.ToString().ToLowerInvariant(),
                    ContainingArity: containingType.Arity,
                    Method: stubMethod,
                    BindDiagnostics: new EquatableArray<DiagnosticInfo>(new[] { diag }),
                    HasMethodLevelError: false,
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
                NullcoDiagnostics.Nlc002ClassNotPartial,
                classLocationInfo,
                new EquatableArray<string>(new[] { containingType.ToDisplayString() })));
        }

        var bind = ParameterBinder.Bind(method, sql, compilation, cancellationToken, isPageReturnShape: returnShape.Kind == ReturnShapeKind.PageOfEntity);

        // v3.2 PR#10: derived query が StartsWith/EndsWith/Contains 述語 (= wrap parameter) を持つ場合、
        // SQL の placeholder は @wrapParamStartsWith 等を含むが (v3.4 hotfix-B 以降は letter 始まり)、
        // method 引数には対応しない。
        // 対処: (1) bind.Parameters から wrap source の元引数を取り除き、 wrap 用 ParameterModel を追加、
        //       (2) ParameterBinder が出した NLC004 (wrap placeholder 未対応) / NLC005 (source param unused)
        //           を抑止する。
        var derivedWraps = derived.Value.WrapParameters;
        var adjustedParameters = bind.Parameters;
        var adjustedDiagnostics = bind.Diagnostics;
        if (derivedWraps.Length > 0)
        {
            var sourceParamNames = new System.Collections.Generic.HashSet<string>(System.StringComparer.Ordinal);
            var wrapLocalNames = new System.Collections.Generic.HashSet<string>(System.StringComparer.Ordinal);
            for (var i = 0; i < derivedWraps.Length; i++)
            {
                sourceParamNames.Add(derivedWraps[i].SourceParamName);
                wrapLocalNames.Add(derivedWraps[i].LocalVarName);
            }
            // 同じ引数を = などにも使うなら、 元の引数も渡す
            sourceParamNames.ExceptWith(SqlTokenizer.ExtractPlaceholderNames(sql));
            adjustedParameters = AdjustParametersForWraps(bind.Parameters, derivedWraps, sourceParamNames);
            adjustedDiagnostics = FilterWrapDiagnostics(bind.Diagnostics, sourceParamNames, wrapLocalNames);
        }

        var queryMethod = new QueryMethodModel(
            MethodName: method.Name,
            Sql: sql,
            ReturnShape: returnShape,
            Entity: entity,
            Parameters: adjustedParameters,
            SignatureParameters: bind.SignatureParameters,
            CancellationTokenParamName: bind.CancellationTokenParamName,
            TransactionParamName: bind.TransactionParamName,
            DialectTypeName: null,
            Location: location,
            DerivedWrapParameters: derivedWraps,
            IsDerivedFromMethodName: true);

        var combined = MergeDiagnostics(preDiagnostics, adjustedDiagnostics);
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
            QueryFilePath: null,
            Derivation: new DerivationSource(new EquatableArray<MethodNameQueryParser.MethodParam>(derivationParameters), entityClassName ?? string.Empty, entity.Value));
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
                if (et is not null && et.TypeKind != TypeKind.Interface && !ReturnShapeAnalyzer.IsScalarType(et))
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
                    or "Nullco.Abstractions.Page<T>")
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

    /// <summary>
    /// v3.2 PR#10: wrap source の元引数 (例 "name") を bind.Parameters から除外し、 wrap parameter
    /// (例 "wrapNameStartsWith" / string / Scalar / non-nullable; v3.4 hotfix-B 以降は letter 始まり) を末尾に追加する。
    /// 元引数は SignatureParameters には残るため、 ユーザー API には影響しない。
    /// </summary>
    private static EquatableArray<ParameterModel> AdjustParametersForWraps(
        EquatableArray<ParameterModel> original,
        EquatableArray<MethodNameQueryParser.DerivedWrapParameter> wraps,
        System.Collections.Generic.HashSet<string> sourceParamNames)
    {
        var list = new List<ParameterModel>(original.Length + wraps.Length);
        for (var i = 0; i < original.Length; i++)
        {
            var p = original[i];
            if (sourceParamNames.Contains(p.Name)) continue;
            list.Add(p);
        }
        for (var i = 0; i < wraps.Length; i++)
        {
            var w = wraps[i];
            list.Add(new ParameterModel(
                Name: w.LocalVarName,
                TypeFullName: "string",
                Kind: ParameterKind.Scalar,
                IsNullable: false,
                ExpandedProperties: EquatableArray<PocoPropertyBinding>.Empty));
        }
        return new EquatableArray<ParameterModel>(list.ToArray());
    }

    /// <summary>
    /// v3.2 PR#10: wrap source 名による NLC005 (unused parameter) と wrap local 名による NLC004
    /// (placeholder unmatched) は false-positive のため除外する。
    /// </summary>
    private static EquatableArray<DiagnosticInfo> FilterWrapDiagnostics(
        EquatableArray<DiagnosticInfo> diagnostics,
        System.Collections.Generic.HashSet<string> sourceParamNames,
        System.Collections.Generic.HashSet<string> wrapLocalNames)
    {
        if (diagnostics.Length == 0) return diagnostics;
        var list = new List<DiagnosticInfo>(diagnostics.Length);
        for (var i = 0; i < diagnostics.Length; i++)
        {
            var d = diagnostics[i];
            if (d.MessageArgs.Length == 1)
            {
                var arg = d.MessageArgs[0];
                if (d.Descriptor.Id == "NLC005" && sourceParamNames.Contains(arg)) continue;
                if (d.Descriptor.Id == "NLC004" && wrapLocalNames.Contains(arg)) continue;
            }
            list.Add(d);
        }
        return list.Count == 0 ? EquatableArray<DiagnosticInfo>.Empty : new EquatableArray<DiagnosticInfo>(list.ToArray());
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
            if (id is "NLC001" or "NLC002" or "NLC006" or "NLC009")
            {
                return true;
            }
        }
        return false;
    }
}
