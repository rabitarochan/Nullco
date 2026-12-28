using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Nullco.Aggregates;
using Nullco.Models;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NullcoDiagnostics = Nullco.Diagnostics.Diagnostics;

namespace Nullco.Parsing;

internal static class QueryMethodParser
{
    internal const string NullcoDialectAttributeMetadataName = "Nullco.NullcoDialectAttribute";
    // v3.2 PR#14
    internal const string NullcoStoredProcedureAttributeMetadataName = "Nullco.NullcoStoredProcedureAttribute";
    internal const string NullcoOutputAttributeMetadataName = "Nullco.NullcoOutputAttribute";
    internal const string DbParameterMetadataName = "System.Data.Common.DbParameter";
    // v3.3 PR#16 H-10
    internal const string NullcoUseConnectionAttributeMetadataName = "Nullco.NullcoUseConnectionAttribute";

    // Parsing always runs with the default SnakeCase convention. The actual MSBuild-driven
    // convention is applied later by NamingConventionRewriter (Generator pipeline). Keeping the
    // signature free of namingKind makes the dead path explicit.
    public static RawQueryMethod? Parse(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken)
        => Parse(context, cancellationToken, fromQueryFileAttribute: false);

    public static RawQueryMethod? ParseQueryFile(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken)
        => Parse(context, cancellationToken, fromQueryFileAttribute: true);

    // v3.2 PR#14: Stored Procedure 経路の入口。 SQL 解析を完全にスキップし、 SP 名を Sql フィールドに格納する。
    public static RawQueryMethod? ParseStoredProcedure(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken)
        => ParseSp(context, cancellationToken);

    private static RawQueryMethod? Parse(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken, bool fromQueryFileAttribute)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (context.TargetSymbol is not IMethodSymbol method)
        {
            return null;
        }
        if (context.TargetNode is not MethodDeclarationSyntax methodNode)
        {
            return null;
        }

        var attributeData = context.Attributes.FirstOrDefault();
        if (attributeData is null)
        {
            return null;
        }

        if (method.ContainingType is not INamedTypeSymbol containingType)
        {
            return null;
        }

        string sql;
        string? queryFilePath = null;
        if (fromQueryFileAttribute)
        {
            // [NullcoQueryFile("path")] only carries the file path; SQL is resolved later from AdditionalTexts.
            queryFilePath = attributeData.ConstructorArguments.Length > 0
                            && attributeData.ConstructorArguments[0].Value is string p
                ? p
                : null;
            sql = string.Empty;
        }
        else
        {
            sql = attributeData.ConstructorArguments.Length > 0
                  && attributeData.ConstructorArguments[0].Value is string s
                ? s
                : string.Empty;
        }

        // SQL の中の C# の式を先に parameter と条件の名前へ置き換え、 以降は式の無い SQL と同じに扱う
        var expressions = fromQueryFileAttribute ? null : SqlExpressionBinder.Bind(method, methodNode, context.SemanticModel, cancellationToken);
        if (expressions is not null)
        {
            sql = expressions.Sql;
        }

        var location = LocationInfo.CreateFrom(methodNode) ?? default;

        var compilation = context.SemanticModel.Compilation;
        var returnShape = ReturnShapeAnalyzer.Analyze(method.ReturnType, compilation);

        var preDiagnostics = new List<DiagnosticInfo>();

        var methodIsPartial = methodNode.Modifiers.Any(t => t.IsKind(SyntaxKind.PartialKeyword));
        if (!methodIsPartial)
        {
            preDiagnostics.Add(new DiagnosticInfo(
                NullcoDiagnostics.Nlc001MethodNotPartial,
                location,
                new EquatableArray<string>(new[] { method.Name })));
        }

        if (!ContainingClassIsPartial(containingType))
        {
            var classLocation = containingType.Locations.FirstOrDefault();
            var classLocationInfo = classLocation is null ? (LocationInfo?)null : LocationInfo.CreateFrom(classLocation);
            preDiagnostics.Add(new DiagnosticInfo(
                NullcoDiagnostics.Nlc002ClassNotPartial,
                classLocationInfo,
                new EquatableArray<string>(new[] { containingType.ToDisplayString() })));
        }

        if (string.IsNullOrWhiteSpace(sql) && queryFilePath is null)
        {
            // When [NullcoQueryFile] is in play, SQL emptiness is re-evaluated after AdditionalTexts resolution.
            preDiagnostics.Add(new DiagnosticInfo(
                NullcoDiagnostics.Nlc009EmptyQuery,
                location,
                new EquatableArray<string>(new[] { method.Name })));
        }

        if (returnShape.Kind == ReturnShapeKind.Unknown)
        {
            preDiagnostics.Add(new DiagnosticInfo(
                NullcoDiagnostics.Nlc006UnsupportedReturnType,
                location,
                new EquatableArray<string>(new[] { method.ReturnType.ToDisplayString() })));
        }

        // N-4: SQL を 1 回だけ tokenize し、 下流 helper にキャッシュ列を持ち回す。
        // ExpandSelectStar で SQL が書き換わった場合のみ token 列を再構築する。
        var sqlTokens = string.IsNullOrEmpty(sql)
            ? System.Array.Empty<SqlToken>()
            : SqlTokenizer.Tokenize(sql);

        var bind = ParameterBinder.Bind(method, sql, sqlTokens, compilation, cancellationToken, isPageReturnShape: returnShape.Kind == ReturnShapeKind.PageOfEntity, expressions);
        if (expressions is not null)
        {
            preDiagnostics.AddRange(expressions.Diagnostics);
        }

        string? unexpandedSql = null;

        EntityShapeModel? entity = null;
        var returnsAggregate = false;
        if (returnShape.Kind == ReturnShapeKind.SingleEntity
            || returnShape.Kind == ReturnShapeKind.Collection
            || returnShape.Kind == ReturnShapeKind.AsyncEnumerable
            || returnShape.Kind == ReturnShapeKind.PageOfEntity)
        {
            var entityType = UnwrapEntityType(method.ReturnType, returnShape, compilation);
            if (entityType is not null)
            {
                entity = EntityShapeAnalyzer.Analyze(entityType, compilation);
                if (AppendProjectionInterfaceDiagnostics(entityType, location, preDiagnostics))
                {
                    entity = null;
                }
                returnsAggregate = AggregateSymbols.TryGetAggregate(containingType) is { } contract
                    && SymbolEqualityComparer.Default.Equals(contract.Aggregate, entityType);
            }
        }

        if (entity is { } shape && !returnsAggregate && !string.IsNullOrWhiteSpace(sql))
        {
            var expanded = SelectProjectionAnalyzer.ExpandSelectStar(sql, sqlTokens, shape);
            if (!ReferenceEquals(expanded, sql) && !string.Equals(expanded, sql, System.StringComparison.Ordinal))
            {
                unexpandedSql = sql;
                sql = expanded;
                sqlTokens = SqlTokenizer.Tokenize(sql);
            }
            AppendSelectProjectionDiagnostics(shape, sqlTokens, location, preDiagnostics);
        }

        // v3.2 PR#15: 動的 WHERE (MyBatis 風 {{if}}...{{/if}}) を含む場合は parse failure を NLC017 で報告。
        // NLC013 stub fallback (汎用 derivation failure) とは独立した経路。
        AppendDynamicWhereSyntaxDiagnostics(method.Name, sql, location, preDiagnostics);

        var sqlTokensCache = sqlTokens.Count == 0
            ? EquatableArray<SqlToken>.Empty
            : new EquatableArray<SqlToken>(ToArray(sqlTokens));

        // v3.3 PR#16 H-10: method 側 [NullcoUseConnection("name")] を読み取り、 routing 名を取り出す。
        var useConnectionName = TryGetUseConnectionName(method);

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
            Location: location,
            SqlTokens: sqlTokensCache,
            UseConnectionName: useConnectionName,
            ReturnsAggregate: returnsAggregate,
            Expressions: expressions?.Expressions);

        var ns = containingType.ContainingNamespace is { IsGlobalNamespace: false } nsSym
            ? nsSym.ToDisplayString()
            : string.Empty;

        var combinedDiagnostics = MergeDiagnostics(preDiagnostics, bind.Diagnostics);
        var hasMethodLevelError = HasFatalMethodLevelDiagnostic(combinedDiagnostics);

        var dialectName = TryGetNullcoDialectName(containingType);

        return new RawQueryMethod(
            ContainingNamespace: ns,
            ContainingClassName: containingType.Name,
            ContainingAccessibility: containingType.DeclaredAccessibility.ToString().ToLowerInvariant(),
            ContainingArity: containingType.Arity,
            Method: queryMethod,
            BindDiagnostics: combinedDiagnostics,
            HasMethodLevelError: hasMethodLevelError,
            ContainingDialectName: dialectName,
            QueryFilePath: queryFilePath,
            UnexpandedSql: unexpandedSql);
    }

    /// <summary>
    /// v3.2 PR#14: [NullcoStoredProcedure("sp_name")] 付き method 専用 parse 経路。
    /// SQL 解析 / placeholder 検査 / SELECT 展開を行わず、 SP 名と DbParameter raw bind の情報だけを QueryMethodModel に詰める。
    /// </summary>
    private static RawQueryMethod? ParseSp(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (context.TargetSymbol is not IMethodSymbol method) return null;
        if (context.TargetNode is not MethodDeclarationSyntax methodNode) return null;
        if (method.ContainingType is not INamedTypeSymbol containingType) return null;

        var attributeData = context.Attributes.FirstOrDefault();
        if (attributeData is null) return null;

        var spName = attributeData.ConstructorArguments.Length > 0
                     && attributeData.ConstructorArguments[0].Value is string s
            ? s
            : string.Empty;

        var location = LocationInfo.CreateFrom(methodNode) ?? default;
        var compilation = context.SemanticModel.Compilation;
        var returnShape = ReturnShapeAnalyzer.Analyze(method.ReturnType, compilation);

        var preDiagnostics = new List<DiagnosticInfo>();

        var methodIsPartial = methodNode.Modifiers.Any(t => t.IsKind(SyntaxKind.PartialKeyword));
        if (!methodIsPartial)
        {
            preDiagnostics.Add(new DiagnosticInfo(
                NullcoDiagnostics.Nlc001MethodNotPartial,
                location,
                new EquatableArray<string>(new[] { method.Name })));
        }
        if (!ContainingClassIsPartial(containingType))
        {
            var classLocation = containingType.Locations.FirstOrDefault();
            var classLocationInfo = classLocation is null ? (LocationInfo?)null : LocationInfo.CreateFrom(classLocation);
            preDiagnostics.Add(new DiagnosticInfo(
                NullcoDiagnostics.Nlc002ClassNotPartial,
                classLocationInfo,
                new EquatableArray<string>(new[] { containingType.ToDisplayString() })));
        }
        if (string.IsNullOrWhiteSpace(spName))
        {
            preDiagnostics.Add(new DiagnosticInfo(
                NullcoDiagnostics.Nlc009EmptyQuery,
                location,
                new EquatableArray<string>(new[] { method.Name })));
        }
        if (returnShape.Kind == ReturnShapeKind.Unknown)
        {
            preDiagnostics.Add(new DiagnosticInfo(
                NullcoDiagnostics.Nlc006UnsupportedReturnType,
                location,
                new EquatableArray<string>(new[] { method.ReturnType.ToDisplayString() })));
        }

        var bind = BindSpParameters(method, compilation, cancellationToken, preDiagnostics);

        EntityShapeModel? entity = null;
        var returnsAggregate = false;
        if (returnShape.Kind == ReturnShapeKind.SingleEntity
            || returnShape.Kind == ReturnShapeKind.Collection
            || returnShape.Kind == ReturnShapeKind.AsyncEnumerable)
        {
            var entityType = UnwrapEntityType(method.ReturnType, returnShape, compilation);
            if (entityType is not null)
            {
                entity = EntityShapeAnalyzer.Analyze(entityType, compilation);
                if (AppendProjectionInterfaceDiagnostics(entityType, location, preDiagnostics))
                {
                    entity = null;
                }
                returnsAggregate = AggregateSymbols.TryGetAggregate(containingType) is { } contract
                    && SymbolEqualityComparer.Default.Equals(contract.Aggregate, entityType);
            }
        }

        // v3.2 PR#14: MultipleResultSetTuple では各 element 型を個別に EntityShapeAnalyzer で解析する。
        var multiResultEntities = EquatableArray<EntityShapeModel>.Empty;
        if (returnShape.Kind == ReturnShapeKind.MultipleResultSetTuple)
        {
            var fqNames = returnShape.MultipleResultSetElementTypes;
            var entities = new EntityShapeModel[fqNames.Length];
            for (var i = 0; i < fqNames.Length; i++)
            {
                var t = compilation.GetTypeByMetadataName(fqNames[i]);
                if (t is null)
                {
                    // 型解決失敗 — 0 列 placeholder で型エラー無しに留め、 実 mapping は v3.3 で再評価
                    entities[i] = new EntityShapeModel(fqNames[i], EntityConstructionMode.PositionalRecord, EquatableArray<EntityColumnBinding>.Empty);
                }
                else
                {
                    entities[i] = EntityShapeAnalyzer.Analyze(t, compilation);
                    AppendProjectionInterfaceDiagnostics(t, location, preDiagnostics);
                }
            }
            multiResultEntities = new EquatableArray<EntityShapeModel>(entities);
        }

        // v3.3 PR#16 H-10: SP 経路でも [NullcoUseConnection("name")] による routing をサポートする。
        var useConnectionName = TryGetUseConnectionName(method);

        var queryMethod = new QueryMethodModel(
            MethodName: method.Name,
            Sql: spName,
            ReturnShape: returnShape,
            Entity: entity,
            Parameters: bind.Parameters,
            SignatureParameters: bind.SignatureParameters,
            CancellationTokenParamName: bind.CancellationTokenParamName,
            TransactionParamName: bind.TransactionParamName,
            DialectTypeName: null,
            Location: location,
            SqlTokens: EquatableArray<SqlToken>.Empty,
            IsStoredProcedure: true,
            StoredProcedureName: spName,
            MultipleResultSetEntities: multiResultEntities,
            UseConnectionName: useConnectionName,
            ReturnsAggregate: returnsAggregate);

        var ns = containingType.ContainingNamespace is { IsGlobalNamespace: false } nsSym
            ? nsSym.ToDisplayString()
            : string.Empty;

        var combinedDiagnostics = MergeDiagnostics(preDiagnostics, bind.Diagnostics);
        var hasMethodLevelError = HasFatalMethodLevelDiagnostic(combinedDiagnostics);

        var dialectName = TryGetNullcoDialectName(containingType);

        return new RawQueryMethod(
            ContainingNamespace: ns,
            ContainingClassName: containingType.Name,
            ContainingAccessibility: containingType.DeclaredAccessibility.ToString().ToLowerInvariant(),
            ContainingArity: containingType.Arity,
            Method: queryMethod,
            BindDiagnostics: combinedDiagnostics,
            HasMethodLevelError: hasMethodLevelError,
            ContainingDialectName: dialectName,
            QueryFilePath: null);
    }

    /// <summary>
    /// v3.2 PR#14: SP 経路の parameter bind。 SQL を解析しないため placeholder 突合は行わない。
    /// CancellationToken / DbTransaction / DbParameter ([NullcoOutput]) / その他スカラー の 4 種に分類する。
    /// 簡素化のため v3.2 範囲では: DbParameter 型なら attribute 有無に関わらず ParameterKind.DbParameterRaw 扱い (Raw bind を維持)。
    /// v3.2 PR#15: attribute 無しの場合は NLC018 warning を発火し、 ユーザーに明示記述を促す
    /// (Raw bind 挙動は変えない、 将来 Error 昇格余地あり)。
    /// </summary>
    private static ParameterBinder.BindResult BindSpParameters(
        IMethodSymbol method,
        Compilation compilation,
        CancellationToken cancellationToken,
        List<DiagnosticInfo> diagnostics)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var ctSymbol = compilation.GetTypeByMetadataName(ParameterBinder.CancellationTokenMetadataName);
        var txSymbol = compilation.GetTypeByMetadataName(ParameterBinder.DbTransactionMetadataName);
        var dbParamSymbol = compilation.GetTypeByMetadataName(DbParameterMetadataName);
        var enumeratorCancellationSymbol = compilation.GetTypeByMetadataName(ParameterBinder.EnumeratorCancellationAttributeMetadataName);
        // v3.2 PR#15: [NullcoOutput] attribute シンボル (post-init source 由来) を解決する。
        var nullcoOutputSymbol = compilation.GetTypeByMetadataName(NullcoOutputAttributeMetadataName);

        string? ctName = null;
        string? txName = null;
        var resultParams = new List<ParameterModel>(method.Parameters.Length);
        var signatureParams = new List<MethodSignatureParameter>(method.Parameters.Length);

        foreach (var p in method.Parameters)
        {
            // CancellationToken
            if (ctSymbol is not null && SymbolEqualityComparer.Default.Equals(p.Type, ctSymbol))
            {
                ctName ??= p.Name;
                signatureParams.Add(new MethodSignatureParameter(
                    Name: p.Name,
                    TypeFullName: ParameterBinder.CancellationTokenMetadataName,
                    IsNullable: false,
                    Role: MethodSignatureParameterRole.CancellationToken,
                    HasEnumeratorCancellation: HasEnumeratorCancellationFlag(p, enumeratorCancellationSymbol),
                    DefaultValueLiteral: null));
                continue;
            }
            // DbTransaction
            if (txSymbol is not null && InheritsFromOrEquals(p.Type, txSymbol))
            {
                txName ??= p.Name;
                signatureParams.Add(new MethodSignatureParameter(
                    Name: p.Name,
                    TypeFullName: ParameterBinder.DbTransactionMetadataName,
                    IsNullable: true,
                    Role: MethodSignatureParameterRole.Transaction,
                    HasEnumeratorCancellation: false,
                    DefaultValueLiteral: null));
                continue;
            }
            // DbParameter (派生含む) → raw bind 経路
            if (dbParamSymbol is not null && InheritsFromOrEquals(p.Type, dbParamSymbol))
            {
                var typeFqName = FormatType(p.Type);
                var isNullable = p.Type.NullableAnnotation == NullableAnnotation.Annotated && p.Type.IsReferenceType;
                // v3.2 PR#15: [NullcoOutput] attribute 無しの場合は NLC018 warning。
                // Raw bind 経路は変えない (既存挙動維持)、 warning emit のみ追加。
                if (nullcoOutputSymbol is not null && !HasNullcoOutputAttribute(p, nullcoOutputSymbol))
                {
                    var paramLocation = p.Locations.FirstOrDefault();
                    var paramLocationInfo = paramLocation is null ? (LocationInfo?)null : LocationInfo.CreateFrom(paramLocation);
                    diagnostics.Add(new DiagnosticInfo(
                        NullcoDiagnostics.Nlc018DbParameterMissingNullcoOutput,
                        paramLocationInfo,
                        new EquatableArray<string>(new[] { p.Name })));
                }
                resultParams.Add(new ParameterModel(
                    Name: p.Name,
                    TypeFullName: typeFqName,
                    Kind: ParameterKind.DbParameterRaw,
                    IsNullable: isNullable));
                signatureParams.Add(new MethodSignatureParameter(
                    Name: p.Name,
                    TypeFullName: typeFqName,
                    IsNullable: isNullable,
                    Role: MethodSignatureParameterRole.Data,
                    HasEnumeratorCancellation: false,
                    DefaultValueLiteral: null));
                continue;
            }

            // それ以外: 通常のスカラー (= IN parameter)
            var fqName = FormatType(p.Type);
            var nullable = IsNullableParamSpRoute(p.Type);
            resultParams.Add(new ParameterModel(
                Name: p.Name,
                TypeFullName: fqName,
                Kind: ParameterKind.Scalar,
                IsNullable: nullable));
            signatureParams.Add(new MethodSignatureParameter(
                Name: p.Name,
                TypeFullName: fqName,
                IsNullable: nullable,
                Role: MethodSignatureParameterRole.Data,
                HasEnumeratorCancellation: false,
                DefaultValueLiteral: null));
        }

        return new ParameterBinder.BindResult(
            Parameters: resultParams.Count == 0
                ? EquatableArray<ParameterModel>.Empty
                : new EquatableArray<ParameterModel>(resultParams.ToArray()),
            SignatureParameters: signatureParams.Count == 0
                ? EquatableArray<MethodSignatureParameter>.Empty
                : new EquatableArray<MethodSignatureParameter>(signatureParams.ToArray()),
            CancellationTokenParamName: ctName,
            TransactionParamName: txName,
            Diagnostics: EquatableArray<DiagnosticInfo>.Empty);
    }

    private static bool HasEnumeratorCancellationFlag(IParameterSymbol p, INamedTypeSymbol? attrSymbol)
    {
        if (attrSymbol is null) return false;
        foreach (var a in p.GetAttributes())
        {
            if (a.AttributeClass is not null && SymbolEqualityComparer.Default.Equals(a.AttributeClass, attrSymbol))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// v3.2 PR#15: SP 経路の DbParameter 引数に <c>[NullcoOutput]</c> attribute が付いているか判定する。
    /// 付いていない場合 NLC018 warning を発火する (Raw bind 挙動は維持)。
    /// </summary>
    private static bool HasNullcoOutputAttribute(IParameterSymbol p, INamedTypeSymbol attrSymbol)
    {
        foreach (var a in p.GetAttributes())
        {
            if (a.AttributeClass is not null && SymbolEqualityComparer.Default.Equals(a.AttributeClass, attrSymbol))
            {
                return true;
            }
        }
        return false;
    }

    private static bool InheritsFromOrEquals(ITypeSymbol type, INamedTypeSymbol target)
    {
        for (ITypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, target))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsNullableParamSpRoute(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return true;
        }
        return type.NullableAnnotation == NullableAnnotation.Annotated && type.IsReferenceType;
    }

    private static readonly SymbolDisplayFormat SpFullyQualifiedNoGlobal = SymbolDisplayFormat.FullyQualifiedFormat
        .WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted);

    private static string FormatType(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return named.TypeArguments[0].WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(SpFullyQualifiedNoGlobal);
        }
        var keyword = type.SpecialType switch
        {
            SpecialType.System_Boolean => "bool",
            SpecialType.System_Byte => "byte",
            SpecialType.System_SByte => "sbyte",
            SpecialType.System_Char => "char",
            SpecialType.System_Int16 => "short",
            SpecialType.System_UInt16 => "ushort",
            SpecialType.System_Int32 => "int",
            SpecialType.System_UInt32 => "uint",
            SpecialType.System_Int64 => "long",
            SpecialType.System_UInt64 => "ulong",
            SpecialType.System_Single => "float",
            SpecialType.System_Double => "double",
            SpecialType.System_Decimal => "decimal",
            SpecialType.System_String => "string",
            SpecialType.System_Object => "object",
            _ => null,
        };
        if (keyword is not null) return keyword;
        return type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(SpFullyQualifiedNoGlobal);
    }

    /// <summary>
    /// v3.2 PR#15: SQL に 動的 WHERE DSL ({{if cond}}...{{/if}}) を含み、 かつ parse 失敗した場合に
    /// NLC017 (動的 WHERE 構文エラー) を診断列に追加する。 動的構文を含まない SQL はノーオペレーション。
    /// </summary>
    internal static void AppendDynamicWhereSyntaxDiagnostics(
        string methodName,
        string? sql,
        LocationInfo? location,
        List<DiagnosticInfo> diagnostics)
    {
        if (string.IsNullOrEmpty(sql)) return;
        if (!DynamicSqlParser.ContainsDynamicSyntax(sql)) return;
        var template = DynamicSqlParser.Parse(sql);
        if (!template.HasParseError) return;
        diagnostics.Add(new DiagnosticInfo(
            NullcoDiagnostics.Nlc017DynamicWhereSyntaxError,
            location,
            new EquatableArray<string>(new[] { methodName, template.ParseErrorMessage ?? string.Empty })));
    }

    /// <summary>戻り値の interface を実装できなければ診断を足し、 <c>true</c> を返す。</summary>
    private static bool AppendProjectionInterfaceDiagnostics(ITypeSymbol type, LocationInfo? location, List<DiagnosticInfo> diagnostics)
    {
        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Interface } projection
            || ProjectionInterfaceAnalyzer.GetProperties(projection, out var failure) is not null)
        {
            return false;
        }
        diagnostics.Add(new DiagnosticInfo(
            NullcoDiagnostics.Nlc023ProjectionInterfaceInvalid,
            location,
            new EquatableArray<string>(new[] { projection.ToDisplayString(), failure ?? string.Empty })));
        return true;
    }

    private static void AppendSelectProjectionDiagnostics(
        EntityShapeModel entity,
        IReadOnlyList<SqlToken> sqlTokens,
        LocationInfo? location,
        List<DiagnosticInfo> diagnostics)
    {
        var projection = SelectProjectionAnalyzer.Analyze(sqlTokens);
        if (projection.IsSelectStar || projection.ColumnNames.Count == 0)
        {
            return;
        }

        var known = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < entity.Columns.Length; i++)
        {
            known.Add(entity.Columns[i].ColumnName);
            // member 名直接ヒット (alias が CLR プロパティ名のままのケース) も許容
            known.Add(entity.Columns[i].MemberName);
        }

        for (var i = 0; i < projection.ColumnNames.Count; i++)
        {
            var col = projection.ColumnNames[i];
            if (known.Contains(col)) continue;
            diagnostics.Add(new DiagnosticInfo(
                NullcoDiagnostics.Nlc008EntityColumnUnresolved,
                location,
                new EquatableArray<string>(new[] { entity.TypeFullName, col })));
        }
    }

    private static SqlToken[] ToArray(IReadOnlyList<SqlToken> tokens)
    {
        var arr = new SqlToken[tokens.Count];
        for (var i = 0; i < tokens.Count; i++)
        {
            arr[i] = tokens[i];
        }
        return arr;
    }

    /// <summary>
    /// v3.3 PR#16 H-10: method symbol から [NullcoUseConnection("name")] を取り出す。 該当なしの場合 null。
    /// </summary>
    private static string? TryGetUseConnectionName(IMethodSymbol method)
    {
        foreach (var attr in method.GetAttributes())
        {
            var fullName = attr.AttributeClass?.ToDisplayString();
            if (fullName == NullcoUseConnectionAttributeMetadataName
                && attr.ConstructorArguments.Length > 0
                && attr.ConstructorArguments[0].Value is string name
                && !string.IsNullOrEmpty(name))
            {
                return name;
            }
        }
        return null;
    }

    private static string? TryGetNullcoDialectName(INamedTypeSymbol type)
    {
        foreach (var attr in type.GetAttributes())
        {
            var fullName = attr.AttributeClass?.ToDisplayString();
            if (fullName == NullcoDialectAttributeMetadataName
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
            // Method-level fatal errors that should prevent code generation for this method
            if (id is "NLC001" or "NLC002" or "NLC006" or "NLC009" or "NLC023")
            {
                return true;
            }
        }
        return false;
    }

    private static bool ContainingClassIsPartial(INamedTypeSymbol type)
    {
        foreach (var declRef in type.DeclaringSyntaxReferences)
        {
            var node = declRef.GetSyntax();
            if (node is TypeDeclarationSyntax decl)
            {
                if (decl.Modifiers.Any(t => t.IsKind(SyntaxKind.PartialKeyword)))
                {
                    return true;
                }
            }
        }
        return false;
    }

    internal static ITypeSymbol? UnwrapEntityType(ITypeSymbol returnType, ReturnShape shape, Compilation compilation)
    {
        // shape.ElementType (fully-qualified, no global::) を信用してシンボルを再解決
        if (!string.IsNullOrEmpty(shape.ElementType))
        {
            var fromShape = compilation.GetTypeByMetadataName(shape.ElementType);
            if (fromShape is not null)
            {
                return fromShape;
            }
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
            // 単一型引数のコレクション系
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
}
