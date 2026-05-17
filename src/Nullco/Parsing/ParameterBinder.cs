using Microsoft.CodeAnalysis;
using Nullco.Models;
using Nullco.Naming;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Nullco.Parsing;

internal static class ParameterBinder
{
    internal const string CancellationTokenMetadataName = "System.Threading.CancellationToken";
    internal const string DbTransactionMetadataName = "System.Data.Common.DbTransaction";
    internal const string EnumeratorCancellationAttributeMetadataName = "System.Runtime.CompilerServices.EnumeratorCancellationAttribute";

    private static readonly SymbolDisplayFormat FullyQualifiedNoGlobal = SymbolDisplayFormat.FullyQualifiedFormat
        .WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted);

    internal readonly record struct BindResult(
        EquatableArray<ParameterModel> Parameters,
        EquatableArray<MethodSignatureParameter> SignatureParameters,
        string? CancellationTokenParamName,
        string? TransactionParamName,
        EquatableArray<DiagnosticInfo> Diagnostics);

    // ParameterBinder always runs with the default SnakeCase convention; the actual MSBuild-driven
    // convention is reapplied later by NamingConventionRewriter on the produced RawQueryMethod.
    // Keeping namingKind out of the signature makes that contract explicit.
    public static BindResult Bind(IMethodSymbol method, string sql, Compilation compilation, CancellationToken cancellationToken, bool isPageReturnShape = false)
        => Bind(method, sql, sql.Length == 0 ? System.Array.Empty<SqlToken>() : SqlTokenizer.Tokenize(sql), compilation, cancellationToken, isPageReturnShape);

    // N-4: tokenize 済の token 列を直接受けるオーバーロード。 caller (QueryMethodParser) が
    // SQL を 1 回 tokenize し、 下流 helper にキャッシュ列を持ち回すために使う。
    public static BindResult Bind(IMethodSymbol method, string sql, IReadOnlyList<SqlToken> sqlTokens, Compilation compilation, CancellationToken cancellationToken, bool isPageReturnShape = false)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var ctSymbol = compilation.GetTypeByMetadataName(CancellationTokenMetadataName);
        var txSymbol = compilation.GetTypeByMetadataName(DbTransactionMetadataName);
        var enumeratorCancellationSymbol = compilation.GetTypeByMetadataName(EnumeratorCancellationAttributeMetadataName);

        var placeholders = ExtractPlaceholders(sqlTokens);
        var structuralPlaceholders = ExtractStructuralPlaceholders(sqlTokens);

        string? ctName = null;
        string? txName = null;
        var txCount = 0;
        var diagnostics = new List<DiagnosticInfo>();
        var resultParams = new List<ParameterModel>(method.Parameters.Length);
        var signatureParams = new List<MethodSignatureParameter>(method.Parameters.Length);

        foreach (var p in method.Parameters)
        {
            var defaultValueLiteral = TryGetDefaultValueLiteral(p);

            // CancellationToken
            if (ctSymbol is not null && SymbolEqualityComparer.Default.Equals(p.Type, ctSymbol))
            {
                ctName ??= p.Name;
                signatureParams.Add(new MethodSignatureParameter(
                    Name: p.Name,
                    TypeFullName: CancellationTokenMetadataName,
                    IsNullable: false,
                    Role: MethodSignatureParameterRole.CancellationToken,
                    HasEnumeratorCancellation: HasEnumeratorCancellation(p, enumeratorCancellationSymbol),
                    DefaultValueLiteral: defaultValueLiteral));
                continue;
            }
            // DbTransaction (派生も許容)
            if (txSymbol is not null && InheritsFromOrEquals(p.Type, txSymbol))
            {
                txCount++;
                txName ??= p.Name;
                signatureParams.Add(new MethodSignatureParameter(
                    Name: p.Name,
                    TypeFullName: DbTransactionMetadataName,
                    IsNullable: true,
                    Role: MethodSignatureParameterRole.Transaction,
                    HasEnumeratorCancellation: false,
                    DefaultValueLiteral: defaultValueLiteral));
                continue;
            }

            var isStructural = structuralPlaceholders.Contains(p.Name);
            var kind = ClassifyDataParameter(p, placeholders);
            var isNullable = IsNullableParameter(p.Type);
            var typeFullName = FormatType(p.Type);
            var expandedProps = (!isStructural && kind == ParameterKind.Poco)
                ? BuildPocoExpansion(p, placeholders)
                : EquatableArray<PocoPropertyBinding>.Empty;
            var isEnum = !isStructural && kind == ParameterKind.Scalar && IsEnumType(p.Type);
            var isPageMagic = isPageReturnShape
                && kind == ParameterKind.Scalar
                && p.Type.SpecialType == SpecialType.System_Int32
                && IsPageMagicArgName(p.Name);
            resultParams.Add(new ParameterModel(
                Name: p.Name,
                TypeFullName: typeFullName,
                Kind: kind,
                IsNullable: isNullable,
                ExpandedProperties: expandedProps,
                IsEnum: isEnum,
                IsStructuralFragment: isStructural,
                IsPageMagicArg: isPageMagic,
                EnumUnderlyingTypeFullName: isEnum ? GetEnumUnderlyingTypeName(p.Type) : null));
            signatureParams.Add(new MethodSignatureParameter(
                Name: p.Name,
                TypeFullName: typeFullName,
                IsNullable: isNullable,
                Role: MethodSignatureParameterRole.Data,
                HasEnumeratorCancellation: false,
                DefaultValueLiteral: defaultValueLiteral));
        }

        if (txCount > 1)
        {
            var location = method.Locations.FirstOrDefault();
            var locationInfo = location is null ? (LocationInfo?)null : LocationInfo.CreateFrom(location);
            diagnostics.Add(new DiagnosticInfo(
                Nullco.Diagnostics.Diagnostics.Null007MultipleTransaction,
                locationInfo,
                new EquatableArray<string>(new[] { method.Name })));
        }

        AppendPlaceholderAndUsageDiagnostics(method, sql, sqlTokens, placeholders, resultParams, diagnostics);

        return new BindResult(
            Parameters: new EquatableArray<ParameterModel>(resultParams.ToArray()),
            SignatureParameters: new EquatableArray<MethodSignatureParameter>(signatureParams.ToArray()),
            CancellationTokenParamName: ctName,
            TransactionParamName: txName,
            Diagnostics: diagnostics.Count == 0
                ? EquatableArray<DiagnosticInfo>.Empty
                : new EquatableArray<DiagnosticInfo>(diagnostics.ToArray()));
    }

    private static bool HasEnumeratorCancellation(IParameterSymbol parameter, INamedTypeSymbol? enumeratorCancellationSymbol)
    {
        if (enumeratorCancellationSymbol is null)
        {
            return false;
        }
        foreach (var attr in parameter.GetAttributes())
        {
            if (attr.AttributeClass is not null
                && SymbolEqualityComparer.Default.Equals(attr.AttributeClass, enumeratorCancellationSymbol))
            {
                return true;
            }
        }
        return false;
    }

    private static string? TryGetDefaultValueLiteral(IParameterSymbol parameter)
    {
        if (!parameter.HasExplicitDefaultValue)
        {
            return null;
        }
        var v = parameter.ExplicitDefaultValue;
        if (v is null)
        {
            // 参照型 = null、 値型 = default(T)
            if (parameter.Type.IsReferenceType
                || (parameter.Type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T))
            {
                return "null";
            }
            return "default";
        }
        return v switch
        {
            bool b => b ? "true" : "false",
            string s => "\"" + EscapeForStringLiteral(s) + "\"",
            char c => "'" + EscapeForCharLiteral(c) + "'",
            _ => System.Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "default",
        };
    }

    private static string EscapeForStringLiteral(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (var c in s)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    private static string EscapeForCharLiteral(char c)
    {
        return c switch
        {
            '\\' => "\\\\",
            '\'' => "\\'",
            '\n' => "\\n",
            '\r' => "\\r",
            '\t' => "\\t",
            _ => c.ToString(),
        };
    }

    private static void AppendPlaceholderAndUsageDiagnostics(
        IMethodSymbol method,
        string sql,
        IReadOnlyList<SqlToken> sqlTokens,
        HashSet<string> placeholders,
        List<ParameterModel> parameters,
        List<DiagnosticInfo> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return;
        }

        var location = method.Locations.FirstOrDefault();
        var locationInfo = location is null ? (LocationInfo?)null : LocationInfo.CreateFrom(location);

        var matchedPlaceholders = new HashSet<string>(System.StringComparer.Ordinal);
        var dataParamNames = new HashSet<string>(System.StringComparer.Ordinal);

        foreach (var p in parameters)
        {
            dataParamNames.Add(p.Name);
            if (p.Kind == ParameterKind.Poco)
            {
                foreach (var binding in p.ExpandedProperties)
                {
                    matchedPlaceholders.Add(binding.SqlName);
                }
            }
            else
            {
                if (placeholders.Contains(p.Name))
                {
                    matchedPlaceholders.Add(p.Name);
                }
            }
        }

        // NULL004: SQL placeholder に対応する引数 / POCO プロパティが無い
        foreach (var ph in placeholders)
        {
            if (matchedPlaceholders.Contains(ph))
            {
                continue;
            }
            diagnostics.Add(new DiagnosticInfo(
                Nullco.Diagnostics.Diagnostics.Null004PlaceholderUnmatched,
                locationInfo,
                new EquatableArray<string>(new[] { ph })));
        }

        // NULL005: メソッド引数 (Scalar / Poco) が SQL で未使用
        // NULL010: InClauseCollection が IN ( @name ) として使われていない
        var inClauseNames = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var m in SqlTokenizer.FindInClauseExpansions(sqlTokens))
        {
            inClauseNames.Add(m.ParamName);
        }

        foreach (var p in parameters)
        {
            switch (p.Kind)
            {
                case ParameterKind.Scalar:
                    if (!placeholders.Contains(p.Name) && !p.IsPageMagicArg)
                    {
                        diagnostics.Add(new DiagnosticInfo(
                            Nullco.Diagnostics.Diagnostics.Null005ParameterUnused,
                            locationInfo,
                            new EquatableArray<string>(new[] { p.Name })));
                    }
                    break;
                case ParameterKind.Poco:
                    if (p.ExpandedProperties.Length == 0)
                    {
                        diagnostics.Add(new DiagnosticInfo(
                            Nullco.Diagnostics.Diagnostics.Null005ParameterUnused,
                            locationInfo,
                            new EquatableArray<string>(new[] { p.Name })));
                    }
                    break;
                case ParameterKind.InClauseCollection:
                    if (!inClauseNames.Contains(p.Name))
                    {
                        diagnostics.Add(new DiagnosticInfo(
                            Nullco.Diagnostics.Diagnostics.Null010CollectionOutsideInClause,
                            locationInfo,
                            new EquatableArray<string>(new[] { p.Name })));
                    }
                    break;
            }
        }
    }

    internal static HashSet<string> ExtractPlaceholders(string sql)
    {
        if (string.IsNullOrEmpty(sql))
        {
            return new HashSet<string>();
        }
        return ExtractPlaceholders(SqlTokenizer.Tokenize(sql));
    }

    internal static HashSet<string> ExtractPlaceholders(IReadOnlyList<SqlToken> tokens)
    {
        var set = new HashSet<string>();
        foreach (var name in SqlTokenizer.ExtractPlaceholderNames(tokens))
        {
            set.Add(name);
        }
        return set;
    }

    private static bool IsPageMagicArgName(string name)
    {
        return string.Equals(name, "pageSize", System.StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "pageIndex", System.StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "page_size", System.StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "page_index", System.StringComparison.OrdinalIgnoreCase);
    }

    internal static HashSet<string> ExtractStructuralPlaceholders(string sql)
    {
        if (string.IsNullOrEmpty(sql))
        {
            return new HashSet<string>(System.StringComparer.Ordinal);
        }
        return ExtractStructuralPlaceholders(SqlTokenizer.Tokenize(sql));
    }

    internal static HashSet<string> ExtractStructuralPlaceholders(IReadOnlyList<SqlToken> tokens)
    {
        var set = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var m in SqlTokenizer.FindStructuralPlaceholders(tokens))
        {
            set.Add(m.Name);
        }
        return set;
    }

    private static ParameterKind ClassifyDataParameter(IParameterSymbol parameter, HashSet<string> placeholders)
    {
        // string は IEnumerable<char> だが Scalar 扱い
        if (parameter.Type.SpecialType == SpecialType.System_String)
        {
            return ParameterKind.Scalar;
        }

        if (IsIEnumerableLike(parameter.Type))
        {
            return ParameterKind.InClauseCollection;
        }

        if (IsPocoCandidate(parameter.Type))
        {
            // 名前一致するスカラー引数として扱える ─ ただし SQL プレースホルダが
            // 引数名と一致しない場合に限り POCO 展開対象とする
            var nameMatches = placeholders.Contains(parameter.Name);
            if (!nameMatches)
            {
                return ParameterKind.Poco;
            }
        }

        return ParameterKind.Scalar;
    }

    private static bool IsPocoCandidate(ITypeSymbol type)
    {
        if (type.SpecialType != SpecialType.None)
        {
            return false;
        }
        if (type is INamedTypeSymbol named
            && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return false;
        }
        if (type.TypeKind != TypeKind.Class
            && type.TypeKind != TypeKind.Struct
            && !(type is INamedTypeSymbol n && n.IsRecord))
        {
            return false;
        }
        // 名前空間で明らかな除外
        var ns = type.ContainingNamespace?.ToDisplayString() ?? string.Empty;
        if (ns is "System" or "System.Threading" or "System.Threading.Tasks" or "System.Data" or "System.Data.Common")
        {
            return false;
        }
        // 一応既知名で弾く
        var fq = type.ToDisplayString(FullyQualifiedNoGlobal);
        if (fq is "System.DateTime" or "System.DateTimeOffset" or "System.Guid" or "System.TimeSpan"
            or "System.DateOnly" or "System.TimeOnly")
        {
            return false;
        }
        return true;
    }

    private static EquatableArray<PocoPropertyBinding> BuildPocoExpansion(IParameterSymbol parameter, HashSet<string> placeholders)
    {
        if (parameter.Type is not INamedTypeSymbol named)
        {
            return EquatableArray<PocoPropertyBinding>.Empty;
        }

        var bindings = new List<PocoPropertyBinding>();
        foreach (var member in named.GetMembers())
        {
            if (member is not IPropertySymbol prop)
            {
                continue;
            }
            if (prop.IsStatic || prop.IsImplicitlyDeclared)
            {
                continue;
            }
            if (prop.DeclaredAccessibility != Accessibility.Public)
            {
                continue;
            }
            if (prop.GetMethod is null || prop.GetMethod.DeclaredAccessibility != Accessibility.Public)
            {
                continue;
            }

            // SqlName follows the default SnakeCase convention; NamingConventionRewriter reapplies the
            // MSBuild-driven convention on the produced RawQueryMethod later.
            var sqlName = NamingConvention.Convert(NamingConventionKind.SnakeCase, prop.Name);

            // SQL placeholders と一致するもののみ採用 (ただし v1 では空でも一致を信用しない:
            // E-9 で NULL004 を出すため、ここでは「placeholders に含まれている」もののみ採用する
            // が、 placeholders が空 (= SQL を解析できなかった) ケースでは全件採用する)
            if (placeholders.Count > 0 && !placeholders.Contains(sqlName) && !placeholders.Contains(prop.Name))
            {
                continue;
            }

            // 一致したらキー名は placeholders 側のものに揃える
            string keySqlName = sqlName;
            if (placeholders.Contains(prop.Name) && !placeholders.Contains(sqlName))
            {
                keySqlName = prop.Name;
            }

            var access = parameter.Name + "." + prop.Name;
            var typeFullName = FormatType(prop.Type);
            var isNullable = IsNullableParameter(prop.Type);
            var isEnum = IsEnumType(prop.Type);
            bindings.Add(new PocoPropertyBinding(keySqlName, access, typeFullName, isNullable, prop.Name, isEnum));
        }

        return bindings.Count == 0
            ? EquatableArray<PocoPropertyBinding>.Empty
            : new EquatableArray<PocoPropertyBinding>(bindings.ToArray());
    }

    private static bool IsIEnumerableLike(ITypeSymbol type)
    {
        if (type.SpecialType == SpecialType.System_String)
        {
            return false;
        }
        // 配列は IEnumerable<T> を実装する
        if (type.TypeKind == TypeKind.Array)
        {
            return true;
        }
        // 自身が IEnumerable<T> なら true
        if (type is INamedTypeSymbol named && named.IsGenericType
            && named.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)
        {
            return true;
        }
        // 実装インターフェースを走査
        foreach (var iface in type.AllInterfaces)
        {
            if (iface.IsGenericType && iface.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)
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

    private static bool IsEnumType(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return named.TypeArguments[0].TypeKind == TypeKind.Enum;
        }
        return type.TypeKind == TypeKind.Enum;
    }

    /// <summary>
    /// v3.0 N-1: enum の underlying 型 ("byte"/"short"/"int"/"long" 等) を返す。 enum でなければ null。
    /// </summary>
    private static string? GetEnumUnderlyingTypeName(ITypeSymbol type)
    {
        var effective = type;
        if (type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            effective = named.TypeArguments[0];
        }
        if (effective.TypeKind != TypeKind.Enum)
        {
            return null;
        }
        if (effective is INamedTypeSymbol enumNamed && enumNamed.EnumUnderlyingType is { } underlying)
        {
            return underlying.SpecialType switch
            {
                SpecialType.System_Byte => "byte",
                SpecialType.System_SByte => "sbyte",
                SpecialType.System_Int16 => "short",
                SpecialType.System_UInt16 => "ushort",
                SpecialType.System_Int32 => "int",
                SpecialType.System_UInt32 => "uint",
                SpecialType.System_Int64 => "long",
                SpecialType.System_UInt64 => "ulong",
                _ => "int",
            };
        }
        return "int";
    }

    private static bool IsNullableParameter(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return true;
        }
        return type.NullableAnnotation == NullableAnnotation.Annotated && type.IsReferenceType;
    }

    private static string FormatType(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return named.TypeArguments[0].WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(FullyQualifiedNoGlobal);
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
        if (keyword is not null)
        {
            return keyword;
        }
        return type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(FullyQualifiedNoGlobal);
    }
}
