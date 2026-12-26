using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Nullco.Models;
using Nullco.Parsing;

namespace Nullco.Aggregates;

/// <summary>
/// Spring Data と同じ規則でメソッド名を解釈し、 <c>Aggregates</c> への query に変換する。
/// 引数は名前ではなく並び順で述語に対応する。 Sort / PageRequest / Limit / CancellationToken は位置を問わない。
/// </summary>
internal sealed class DerivedMethodBuilder(Compilation compilation, INamedTypeSymbol aggregate, IReadOnlyList<(string Path, ITypeSymbol Type)> columns)
{
    private const string Ns = "global::Nullco.Abstractions.";

    private enum Verb
    {
        Find,
        Count,
        Exists,
        Delete,
    }

    private static readonly (string Text, Verb Verb)[] Verbs =
    {
        ("Find", Verb.Find), ("Get", Verb.Find), ("Read", Verb.Find), ("Query", Verb.Find), ("Search", Verb.Find), ("Stream", Verb.Find),
        ("Count", Verb.Count), ("Exists", Verb.Exists), ("Delete", Verb.Delete), ("Remove", Verb.Delete),
    };

    // SplitPredicates はプロパティ名の最長一致に entity の列名を使うため、 path から "." を除いた名前を列として渡す
    private readonly EntityShapeModel _names = new(
        aggregate.Name,
        EntityConstructionMode.InitProperties,
        new EquatableArray<EntityColumnBinding>(columns.Select(c => new EntityColumnBinding(c.Path, c.Path.Replace(".", string.Empty), string.Empty, false)).ToArray()));

    public static bool HasKnownVerb(string methodName) => MatchVerb(methodName) is not null;

    /// <summary>失敗した場合は <paramref name="failure"/> に理由が入る。</summary>
    public DerivedMethodModel? Build(IMethodSymbol method, bool isPartial, out string? failure)
    {
        var result = Build(method, method.Name, isPartial, out failure);
        if (result is null && method.Name.EndsWith("Async", StringComparison.Ordinal))
        {
            // "IsAsync" のようなプロパティ名を壊さないよう、 そのままの名前で解釈できなかったときだけ接尾辞を外す
            result = Build(method, method.Name.Substring(0, method.Name.Length - "Async".Length), isPartial, out failure);
        }
        return result;
    }

    /// <summary>解釈できなかった partial method に CS8795 を出させないための実装。</summary>
    public static DerivedMethodModel BuildStub(IMethodSymbol method, bool isPartial, string reason)
        => new(Signature(method, isPartial, isAsync: false),
            "throw new global::System.NotSupportedException(" + AggregateSymbols.Literal("Query derivation failed for '" + method.Name + "': " + reason) + ");", null);

    private static (string Text, Verb Verb)? MatchVerb(string name)
    {
        foreach (var candidate in Verbs)
        {
            if (name.StartsWith(candidate.Text, StringComparison.Ordinal)
                && (name.Length == candidate.Text.Length || !char.IsLower(name[candidate.Text.Length])))
            {
                return candidate;
            }
        }
        return null;
    }

    private DerivedMethodModel? Build(IMethodSymbol method, string name, bool isPartial, out string? failure)
    {
        if (MatchVerb(name) is not { } verb)
        {
            failure = "the name must start with Find, Get, Read, Query, Search, Stream, Count, Exists, Delete or Remove";
            return null;
        }
        if (method.IsGenericMethod || method.Parameters.Any(p => p.RefKind != RefKind.None))
        {
            failure = "generic methods and ref parameters are not supported";
            return null;
        }

        var (subject, predicate, orderBy) = Split(name.Substring(verb.Text.Length));
        var distinct = false;
        int? limit = null;
        if (!ParseSubject(subject, ref distinct, ref limit, out failure))
        {
            return null;
        }
        if (verb.Verb is Verb.Count or Verb.Exists && (limit is not null || distinct || orderBy is not null))
        {
            failure = "Count and Exists do not support Distinct, First, Top or OrderBy";
            return null;
        }
        if (predicate is null && verb.Verb == Verb.Find && subject.Length == 0 && orderBy is null)
        {
            failure = "expected 'By' or 'All' after the verb";
            return null;
        }

        var special = SpecialParameters.Extract(method, compilation, out var values);
        if (special.Unsupported is { } unsupported)
        {
            failure = unsupported;
            return null;
        }
        if (verb.Verb is Verb.Count or Verb.Exists or Verb.Delete && (special.Sort ?? special.Page ?? special.Limit) is not null)
        {
            failure = "Sort, PageRequest and Limit are supported only on Find methods";
            return null;
        }

        string? criteria = null;
        if (predicate is not null)
        {
            criteria = BuildCriteria(predicate, values, out failure);
            if (criteria is null)
            {
                return null;
            }
        }
        else if (values.Count > 0)
        {
            failure = "parameter '" + values[0].Name + "' has no predicate in the method name";
            return null;
        }

        string? sort = null;
        if (orderBy is not null)
        {
            sort = BuildSort(orderBy, out failure);
            if (sort is null)
            {
                return null;
            }
        }

        var initializers = new List<string>();
        if (criteria is not null) initializers.Add("Criteria = " + criteria);
        if (sort is not null) initializers.Add("Sort = " + sort);
        if (limit is { } n) initializers.Add("Limit = " + n.ToString(CultureInfo.InvariantCulture));
        if (distinct) initializers.Add("Distinct = true");
        if (LockMode(method) is { } lockMode) initializers.Add("Lock = " + Ns + "LockMode." + lockMode);
        var query = initializers.Count == 0
            ? Ns + "AggregateQuery.All"
            : "new " + Ns + "AggregateQuery { " + string.Join(", ", initializers) + " }";
        if (special.Sort is { } sortParameter) query += ".OrderBy(" + sortParameter + ")";
        if (special.Limit is { } limitParameter) query += ".Take(" + limitParameter + ".Max)";

        return verb.Verb == Verb.Find
            ? BuildFind(method, isPartial, query, limit, special, out failure)
            : BuildScalar(method, isPartial, verb.Verb, query, special, out failure);
    }

    // ---------- 名前の分解 ----------

    private static (string Subject, string? Predicate, string? OrderBy) Split(string rest)
    {
        string? orderBy = null;
        var order = rest.IndexOf("OrderBy", StringComparison.Ordinal);
        if (order >= 0)
        {
            orderBy = rest.Substring(order + "OrderBy".Length);
            rest = rest.Substring(0, order);
        }
        for (var i = rest.IndexOf("By", StringComparison.Ordinal); i >= 0; i = rest.IndexOf("By", i + 1, StringComparison.Ordinal))
        {
            if (i + 2 < rest.Length && char.IsUpper(rest[i + 2]))
            {
                return (rest.Substring(0, i), rest.Substring(i + 2), orderBy);
            }
        }
        return (rest, null, orderBy);
    }

    /// <summary>動詞と By の間。 Distinct / First / Top 以外の語 (FindOrdersBy の Orders) は Spring と同じく読み飛ばす。</summary>
    private static bool ParseSubject(string subject, ref bool distinct, ref int? limit, out string? failure)
    {
        failure = null;
        if (subject.StartsWith("Distinct", StringComparison.Ordinal))
        {
            distinct = true;
            subject = subject.Substring("Distinct".Length);
        }
        var keyword = subject.StartsWith("First", StringComparison.Ordinal) ? "First"
            : subject.StartsWith("Top", StringComparison.Ordinal) ? "Top"
            : null;
        if (keyword is null || (subject.Length > keyword.Length && char.IsLower(subject[keyword.Length])))
        {
            return true;
        }
        var digits = new string(subject.Skip(keyword.Length).TakeWhile(char.IsDigit).ToArray());
        if (digits.Length == 0)
        {
            limit = 1;
            return true;
        }
        if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count < 1)
        {
            failure = "'" + keyword + digits + "' is not a valid limit";
            return false;
        }
        limit = count;
        return true;
    }

    // ---------- 条件 ----------

    private string? BuildCriteria(string text, List<IParameterSymbol> values, out string? failure)
    {
        var allIgnoreCase = false;
        foreach (var suffix in new[] { "AllIgnoreCase", "AllIgnoringCase" })
        {
            if (text.EndsWith(suffix, StringComparison.Ordinal))
            {
                allIgnoreCase = true;
                text = text.Substring(0, text.Length - suffix.Length);
            }
        }
        var predicates = MethodNameQueryParser.SplitPredicates(text, _names);
        if (predicates is null || predicates.Count == 0)
        {
            failure = "'" + text + "' does not match the properties of '" + aggregate.Name + "'";
            return null;
        }
        var expected = predicates.Sum(p => MethodNameQueryParser.ArgumentCount(p.Operator));
        if (expected != values.Count)
        {
            failure = "the name needs " + expected + " value parameter(s) but the method has " + values.Count;
            return null;
        }

        // AND は OR より強く結合する
        var groups = new List<List<string>>();
        var position = 0;
        foreach (var predicate in predicates)
        {
            var column = FindColumn(predicate.PropName);
            if (column is not { } found)
            {
                failure = "property '" + predicate.PropName + "' not found on '" + aggregate.Name + "'";
                return null;
            }
            var arguments = values.GetRange(position, MethodNameQueryParser.ArgumentCount(predicate.Operator));
            position += arguments.Count;
            foreach (var argument in arguments)
            {
                if (!Accepts(found.Type, argument.Type, predicate.Operator))
                {
                    failure = "parameter '" + argument.Name + "' of type '" + argument.Type.ToDisplayString() + "' cannot be compared with '" + found.Path + "' of type '" + found.Type.ToDisplayString() + "'";
                    return null;
                }
            }
            var isString = found.Type.SpecialType == SpecialType.System_String;
            if (predicate.IgnoreCase && !isString)
            {
                failure = "IgnoreCase requires a string property, but '" + found.Path + "' is not a string";
                return null;
            }
            var ignoreCase = predicate.IgnoreCase || (allIgnoreCase && isString);
            var condition = Comparison(found.Path, predicate.Operator, ignoreCase, arguments.Select(a => AggregateSymbols.Identifier(a.Name)).ToArray());
            if (groups.Count == 0 || predicate.Connector == MethodNameQueryParser.Conn.Or)
            {
                groups.Add(new List<string>());
            }
            groups[groups.Count - 1].Add(condition);
        }
        failure = null;
        return Combine(groups.Select(g => Combine(g, "And")).ToList(), "Or");
    }

    private static string Combine(List<string> parts, string method)
    {
        var sb = new StringBuilder(parts[0]);
        for (var i = 1; i < parts.Count; i++)
        {
            sb.Append('.').Append(method).Append('(').Append(parts[i]).Append(')');
        }
        return sb.ToString();
    }

    private static string Comparison(string path, DerivedPredicateOperator op, bool ignoreCase, string[] arguments)
    {
        var method = op switch
        {
            DerivedPredicateOperator.Equal => "Is",
            DerivedPredicateOperator.NotEqual => "IsNot",
            _ => op.ToString(),
        };
        // 述語側は null を受け付けないため、 null 許容の引数は実行時に ArgumentNullException になる
        var allowsNull = op is DerivedPredicateOperator.Equal or DerivedPredicateOperator.NotEqual;
        return Ns + "Criteria.Where(" + AggregateSymbols.Literal(path) + ")"
            + (ignoreCase ? ".IgnoreCase()" : string.Empty)
            + "." + method + "(" + string.Join(", ", arguments.Select(a => allowsNull ? a : a + "!")) + ")";
    }

    private bool Accepts(ITypeSymbol column, ITypeSymbol argument, DerivedPredicateOperator op)
    {
        if (op is DerivedPredicateOperator.In or DerivedPredicateOperator.NotIn)
        {
            if (argument.SpecialType == SpecialType.System_String)
            {
                return false;
            }
            var element = argument is IArrayTypeSymbol array
                ? array.ElementType
                : new[] { argument }.Concat(argument.AllInterfaces).OfType<INamedTypeSymbol>()
                    .FirstOrDefault(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)?.TypeArguments[0];
            return element is not null && IsComparable(column, element);
        }
        if (op is DerivedPredicateOperator.Like or DerivedPredicateOperator.NotLike or DerivedPredicateOperator.StartsWith
            or DerivedPredicateOperator.EndsWith or DerivedPredicateOperator.Contains or DerivedPredicateOperator.NotContains)
        {
            return column.SpecialType == SpecialType.System_String && argument.SpecialType == SpecialType.System_String;
        }
        return IsComparable(column, argument);
    }

    private bool IsComparable(ITypeSymbol column, ITypeSymbol argument)
    {
        var target = AggregateSymbols.StripNullable(column);
        var source = AggregateSymbols.StripNullable(argument);
        if (SymbolEqualityComparer.Default.Equals(target, source))
        {
            return true;
        }
        if (target is INamedTypeSymbol { TypeArguments.Length: 2 } reference && AggregateSymbols.IsAbstractionsType(target, "AggregateReference"))
        {
            return IsComparable(reference.TypeArguments[1], source);
        }
        var conversion = compilation.ClassifyConversion(source, target);
        return conversion is { IsImplicit: true, IsNumeric: true } or { IsImplicit: true, IsReference: true };
    }

    // ---------- ソート ----------

    /// <summary>"CreatedAtDescNameAsc"、 "CreatedAtDescThenByName" のどちらも受け付ける。</summary>
    private string? BuildSort(string text, out string? failure)
    {
        var orders = new List<string>();
        var position = 0;
        while (position < text.Length)
        {
            if (orders.Count > 0)
            {
                Consume(text, ref position, "ThenBy");
            }
            var match = columns
                .Select(c => (c.Path, Name: c.Path.Replace(".", string.Empty)))
                .Where(c => string.CompareOrdinal(text, position, c.Name, 0, c.Name.Length) == 0
                    && (position + c.Name.Length == text.Length || char.IsUpper(text[position + c.Name.Length])))
                .OrderByDescending(c => c.Name.Length)
                .FirstOrDefault();
            if (match.Path is null)
            {
                break;
            }
            position += match.Name.Length;
            var descending = Consume(text, ref position, "Desc");
            if (!descending)
            {
                Consume(text, ref position, "Asc");
            }
            orders.Add("new " + Ns + "SortOrder(" + AggregateSymbols.Literal(match.Path)
                + (descending ? ", " + Ns + "SortDirection.Descending)" : ")"));
        }
        if (orders.Count == 0 || position < text.Length)
        {
            failure = "OrderBy '" + text.Substring(position) + "' does not match a property of '" + aggregate.Name + "'";
            return null;
        }
        failure = null;
        return Ns + "Sort.By(" + string.Join(", ", orders) + ")";
    }

    private static bool Consume(string text, ref int position, string keyword)
    {
        if (string.CompareOrdinal(text, position, keyword, 0, keyword.Length) != 0
            || (position + keyword.Length < text.Length && !char.IsUpper(text[position + keyword.Length])))
        {
            return false;
        }
        position += keyword.Length;
        return true;
    }

    // ---------- 戻り値 ----------

    private DerivedMethodModel? BuildFind(IMethodSymbol method, bool isPartial, string query, int? limit, SpecialParameters special, out string? failure)
    {
        var (result, isAsync) = UnwrapTask(method.ReturnType);
        if (result is null || result.SpecialType == SpecialType.System_Void)
        {
            failure = "a Find method must return the aggregate, a DTO, or a collection of them";
            return null;
        }
        var shape = Classify(result, out var element);
        if (element is not INamedTypeSymbol { TypeKind: TypeKind.Class } elementType || elementType.SpecialType != SpecialType.None)
        {
            failure = "return type '" + method.ReturnType.ToDisplayString() + "' is not supported";
            return null;
        }

        ProjectionModel? projection = null;
        var target = "Aggregates";
        if (!SymbolEqualityComparer.Default.Equals(elementType, aggregate))
        {
            projection = BuildProjection(elementType, out failure);
            if (projection is null)
            {
                return null;
            }
            target = ProjectionPlaceholder;
        }

        var isPaged = shape is ResultShape.Page or ResultShape.Slice;
        if (isPaged && special.Page is null)
        {
            failure = "a method returning Page<T> or Slice<T> needs a PageRequest parameter";
            return null;
        }
        if (isPaged && limit is not null)
        {
            failure = "First and Top cannot be combined with Page<T> or Slice<T>";
            return null;
        }
        if (!isPaged && special.Page is { } page)
        {
            query += ".OrderBy(" + page + ".Sort).Skip(" + page + ".Offset).Take(" + page + ".PageSize)";
        }

        failure = null;
        var token = special.CancellationToken;
        if (shape == ResultShape.Stream)
        {
            return new DerivedMethodModel(
                Signature(method, isPartial, isAsync: false),
                "return " + target + ".StreamAsync(" + Arguments(query, token) + ");",
                projection);
        }
        var (operation, arguments) = shape switch
        {
            ResultShape.Page => ("FindPage", query + ", " + special.Page),
            ResultShape.Slice => ("FindSlice", query + ", " + special.Page),
            ResultShape.List or ResultShape.Array => ("FindList", query),
            _ => (limit == 1 ? "FindFirst" : "FindOne", query),
        };
        var call = Call(target, operation, arguments, isAsync, token);
        var body = shape switch
        {
            ResultShape.Array => "return (" + call + ").ToArray();",
            ResultShape.Single when !AggregateSymbols.IsNullable(result) && result.NullableAnnotation == NullableAnnotation.NotAnnotated =>
                "return " + call + " ?? throw new " + Ns + "IncorrectResultSizeException("
                + AggregateSymbols.Literal("'" + method.Name + "' expected one result but found none. Return a nullable type to allow no result.") + ");",
            ResultShape.Single => "return " + call + "!;",
            _ => "return " + call + ";",
        };
        return new DerivedMethodModel(Signature(method, isPartial, isAsync), body, projection);
    }

    /// <summary>projection の static field 名は repository 内の通し番号になるため、 emit 段で置き換える。</summary>
    internal const string ProjectionPlaceholder = "__NULLCO_PROJECTION__";

    private static DerivedMethodModel? BuildScalar(IMethodSymbol method, bool isPartial, Verb verb, string query, SpecialParameters special, out string? failure)
    {
        var (result, isAsync) = UnwrapTask(method.ReturnType);
        var isVoid = result is null || result.SpecialType == SpecialType.System_Void;
        var type = result?.SpecialType ?? SpecialType.System_Void;
        var isSupported = verb switch
        {
            Verb.Count => type is SpecialType.System_Int32 or SpecialType.System_Int64,
            Verb.Exists => type is SpecialType.System_Boolean,
            _ => isVoid || type is SpecialType.System_Int32 or SpecialType.System_Int64 or SpecialType.System_Boolean,
        };
        if (!isSupported)
        {
            failure = verb switch
            {
                Verb.Count => "a Count method must return int or long",
                Verb.Exists => "an Exists method must return bool",
                _ => "a Delete method must return void, int, long or bool",
            };
            return null;
        }
        failure = null;
        var call = Call("Aggregates", verb.ToString(), query, isAsync, special.CancellationToken);
        var body = isVoid ? (isAsync ? call.Substring(1, call.Length - 2) : call) + ";"
            : verb == Verb.Exists || type == SpecialType.System_Int64 ? "return " + call + ";"
            : type == SpecialType.System_Boolean ? "return " + call + " > 0;"
            : "return checked((int)" + call + ");";
        return new DerivedMethodModel(Signature(method, isPartial, isAsync), body, null);
    }

    private static string Call(string target, string operation, string arguments, bool isAsync, string? cancellationToken)
        => isAsync
            ? "(await " + target + "." + operation + "Async(" + Arguments(arguments, cancellationToken) + ").ConfigureAwait(false))"
            : target + "." + operation + "(" + arguments + ")";

    private static string Arguments(string arguments, string? cancellationToken)
        => cancellationToken is null ? arguments : arguments + ", " + cancellationToken;

    private enum ResultShape
    {
        Single,
        List,
        Array,
        Page,
        Slice,
        Stream,
    }

    private static ResultShape Classify(ITypeSymbol type, out ITypeSymbol element)
    {
        if (type is IArrayTypeSymbol array)
        {
            element = Strip(array.ElementType);
            return ResultShape.Array;
        }
        if (type is INamedTypeSymbol { TypeArguments.Length: 1 } named)
        {
            element = Strip(named.TypeArguments[0]);
            if (AggregateSymbols.IsAbstractionsType(named, "Page")) return ResultShape.Page;
            if (AggregateSymbols.IsAbstractionsType(named, "Slice")) return ResultShape.Slice;
            if (named.ContainingNamespace?.ToDisplayString() == "System.Collections.Generic")
            {
                if (named.Name == "IAsyncEnumerable") return ResultShape.Stream;
                if (named.Name is "List" or "IList" or "IReadOnlyList" or "IEnumerable" or "ICollection" or "IReadOnlyCollection") return ResultShape.List;
            }
        }
        element = Strip(type);
        return ResultShape.Single;
    }

    private static ITypeSymbol Strip(ITypeSymbol type) => type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);

    /// <summary>Task / ValueTask を外す。 型引数のない Task なら結果は <c>null</c>。</summary>
    private static (ITypeSymbol? Result, bool IsAsync) UnwrapTask(ITypeSymbol type)
        => type is INamedTypeSymbol { Name: "Task" or "ValueTask" } task
            && task.ContainingNamespace?.ToDisplayString() == "System.Threading.Tasks"
                ? (task.TypeArguments.Length == 1 ? task.TypeArguments[0] : null, true)
                : (type, false);

    private ProjectionModel? BuildProjection(INamedTypeSymbol dto, out string? failure)
    {
        var properties = AggregateSymbols.GetProperties(dto);
        var constructor = dto.InstanceConstructors
            .Where(c => c.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal
                && !(c.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(c.Parameters[0].Type, dto)))
            .OrderByDescending(c => c.Parameters.Length)
            .FirstOrDefault();
        if (constructor is null || dto.IsAbstract)
        {
            failure = "the DTO '" + dto.Name + "' has no accessible constructor";
            return null;
        }
        var members = constructor.Parameters.Select(p => (p.Name, p.Type)).ToList();
        var argumentCount = members.Count;
        members.AddRange(properties
            .Where(p => p.SetMethod is { DeclaredAccessibility: Accessibility.Public or Accessibility.Internal }
                && !members.Any(m => string.Equals(m.Name, p.Name, StringComparison.OrdinalIgnoreCase)))
            .Select(p => (p.Name, p.Type)));

        var paths = new List<string>();
        foreach (var (name, type) in members)
        {
            if (FindColumn(name) is not { } column)
            {
                failure = "the DTO member '" + dto.Name + "." + name + "' has no matching column on '" + aggregate.Name + "'";
                return null;
            }
            if (!SymbolEqualityComparer.Default.Equals(AggregateSymbols.StripNullable(column.Type), AggregateSymbols.StripNullable(type)))
            {
                failure = "the DTO member '" + dto.Name + "." + name + "' has a different type from '" + aggregate.Name + "." + column.Path + "'";
                return null;
            }
            paths.Add(column.Path);
        }
        if (paths.Count == 0)
        {
            failure = "the DTO '" + dto.Name + "' has no members to read";
            return null;
        }
        failure = null;
        return new ProjectionModel(
            AggregateSymbols.Display(dto),
            new EquatableArray<string>(paths.ToArray()),
            new EquatableArray<ValueTypeModel>(members.Select(m => EntityModelBuilder.ToValue(m.Type)).ToArray()),
            argumentCount,
            new EquatableArray<string>(members.Select(m => m.Name).ToArray()));
    }

    private (string Path, ITypeSymbol Type)? FindColumn(string name)
    {
        foreach (var column in columns)
        {
            if (string.Equals(column.Path.Replace(".", string.Empty), name, StringComparison.OrdinalIgnoreCase))
            {
                return column;
            }
        }
        return null;
    }

    private static string? LockMode(IMethodSymbol method)
        => AggregateSymbols.FindAttribute(method.GetAttributes(), "Lock") is { ConstructorArguments.Length: 1 } attribute
            ? attribute.ConstructorArguments[0].Value is 1 ? "PessimisticRead" : "PessimisticWrite"
            : null;

    // ---------- signature ----------

    private static string Signature(IMethodSymbol method, bool isPartial, bool isAsync)
    {
        var sb = new StringBuilder();
        sb.Append(isPartial ? SyntaxFacts.GetText(method.DeclaredAccessibility) : "public").Append(' ');
        if (isPartial)
        {
            if (method.IsVirtual) sb.Append("virtual ");
            if (method.IsSealed) sb.Append("sealed ");
            if (method.IsOverride) sb.Append("override ");
        }
        if (isAsync) sb.Append("async ");
        if (isPartial) sb.Append("partial ");
        sb.Append(AggregateSymbols.Display(method.ReturnType)).Append(' ').Append(AggregateSymbols.Identifier(method.Name));
        sb.Append('(').Append(ParameterList(method, withDefaults: !isPartial)).Append(')');
        return sb.ToString();
    }

    /// <summary>partial の実装側に既定値を書くと CS1066 になるため、 interface の実装でだけ出力する。</summary>
    internal static string ParameterList(IMethodSymbol method, bool withDefaults)
        => string.Join(", ", method.Parameters.Select(p =>
            (p.IsParams ? "params " : string.Empty)
            + AggregateSymbols.Display(p.Type) + " " + AggregateSymbols.Identifier(p.Name)
            + (withDefaults && p.HasExplicitDefaultValue && p.ExplicitDefaultValue is null ? " = default" : string.Empty)));

    private sealed record SpecialParameters(string? Sort, string? Page, string? Limit, string? CancellationToken, string? Unsupported)
    {
        public static SpecialParameters Extract(IMethodSymbol method, Compilation compilation, out List<IParameterSymbol> values)
        {
            values = new List<IParameterSymbol>();
            string? sort = null, page = null, limit = null, token = null, unsupported = null;
            var tokenType = compilation.GetTypeByMetadataName("System.Threading.CancellationToken");
            foreach (var parameter in method.Parameters)
            {
                var name = AggregateSymbols.Identifier(parameter.Name);
                if (SymbolEqualityComparer.Default.Equals(parameter.Type, tokenType)) token = name;
                else if (AggregateSymbols.IsAbstractionsType(parameter.Type, "Sort")) sort = name;
                else if (AggregateSymbols.IsAbstractionsType(parameter.Type, "PageRequest")) page = name;
                else if (AggregateSymbols.IsAbstractionsType(parameter.Type, "Limit")) limit = name;
                else if (parameter.Type.Name.EndsWith("Transaction", StringComparison.Ordinal) && parameter.Type.TypeKind == TypeKind.Class)
                    unsupported = "aggregate repositories join transactions through NullcoTransaction, so remove the parameter '" + parameter.Name + "'";
                else values.Add(parameter);
            }
            return new SpecialParameters(sort, page, limit, token, unsupported);
        }
    }
}
