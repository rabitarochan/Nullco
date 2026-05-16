using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Nullco.Models;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NullcoDiagnostics = Nullco.Diagnostics.Diagnostics;

namespace Nullco.Parsing;

internal static class QueryMethodParser
{
    internal const string NullcoDialectAttributeMetadataName = "Nullco.NullcoDialectAttribute";

    // Parsing always runs with the default SnakeCase convention. The actual MSBuild-driven
    // convention is applied later by NamingConventionRewriter (Generator pipeline). Keeping the
    // signature free of namingKind makes the dead path explicit.
    public static RawQueryMethod? Parse(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken)
        => Parse(context, cancellationToken, fromQueryFileAttribute: false);

    public static RawQueryMethod? ParseQueryFile(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken)
        => Parse(context, cancellationToken, fromQueryFileAttribute: true);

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

        var location = LocationInfo.CreateFrom(methodNode) ?? default;

        var compilation = context.SemanticModel.Compilation;
        var returnShape = ReturnShapeAnalyzer.Analyze(method.ReturnType, compilation);

        var preDiagnostics = new List<DiagnosticInfo>();

        var methodIsPartial = methodNode.Modifiers.Any(t => t.IsKind(SyntaxKind.PartialKeyword));
        if (!methodIsPartial)
        {
            preDiagnostics.Add(new DiagnosticInfo(
                NullcoDiagnostics.Null001MethodNotPartial,
                location,
                new EquatableArray<string>(new[] { method.Name })));
        }

        if (!ContainingClassIsPartial(containingType))
        {
            var classLocation = containingType.Locations.FirstOrDefault();
            var classLocationInfo = classLocation is null ? (LocationInfo?)null : LocationInfo.CreateFrom(classLocation);
            preDiagnostics.Add(new DiagnosticInfo(
                NullcoDiagnostics.Null002ClassNotPartial,
                classLocationInfo,
                new EquatableArray<string>(new[] { containingType.ToDisplayString() })));
        }

        if (string.IsNullOrWhiteSpace(sql) && queryFilePath is null)
        {
            // When [NullcoQueryFile] is in play, SQL emptiness is re-evaluated after AdditionalTexts resolution.
            preDiagnostics.Add(new DiagnosticInfo(
                NullcoDiagnostics.Null009EmptyQuery,
                location,
                new EquatableArray<string>(new[] { method.Name })));
        }

        if (returnShape.Kind == ReturnShapeKind.Unknown)
        {
            preDiagnostics.Add(new DiagnosticInfo(
                NullcoDiagnostics.Null006UnsupportedReturnType,
                location,
                new EquatableArray<string>(new[] { method.ReturnType.ToDisplayString() })));
        }

        var bind = ParameterBinder.Bind(method, sql, compilation, cancellationToken, isPageReturnShape: returnShape.Kind == ReturnShapeKind.PageOfEntity);

        EntityShapeModel? entity = null;
        if (returnShape.Kind == ReturnShapeKind.SingleEntity
            || returnShape.Kind == ReturnShapeKind.Collection
            || returnShape.Kind == ReturnShapeKind.AsyncEnumerable
            || returnShape.Kind == ReturnShapeKind.PageOfEntity)
        {
            var entityType = UnwrapEntityType(method.ReturnType, returnShape, compilation);
            if (entityType is not null)
            {
                entity = EntityShapeAnalyzer.Analyze(entityType, compilation);
            }
        }

        if (entity is { } shape && !string.IsNullOrWhiteSpace(sql))
        {
            sql = SelectProjectionAnalyzer.ExpandSelectStar(sql, shape);
            AppendSelectProjectionDiagnostics(shape, sql, location, preDiagnostics);
        }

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
            QueryFilePath: queryFilePath);
    }

    private static void AppendSelectProjectionDiagnostics(
        EntityShapeModel entity,
        string sql,
        LocationInfo? location,
        List<DiagnosticInfo> diagnostics)
    {
        var projection = SelectProjectionAnalyzer.Analyze(sql);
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
                NullcoDiagnostics.Null008EntityColumnUnresolved,
                location,
                new EquatableArray<string>(new[] { entity.TypeFullName, col })));
        }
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
            if (id is "NULL001" or "NULL002" or "NULL006" or "NULL009")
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

    private static ITypeSymbol? UnwrapEntityType(ITypeSymbol returnType, ReturnShape shape, Compilation compilation)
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
                    or "Nullco.Page<T>")
                {
                    return named.TypeArguments[0].WithNullableAnnotation(NullableAnnotation.NotAnnotated);
                }
            }
        }
        return type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
    }
}
