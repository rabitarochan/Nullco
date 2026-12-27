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
/// Spring Data と同じ規則でメソッド名を解釈し、 query の model に変換する。 SQL は DB が決まる emit 段で組み立てる。
/// 引数は名前ではなく並び順で述語に対応する。 Sort / PageRequest / Limit / CancellationToken は位置を問わない。
/// </summary>
internal sealed class DerivedMethodBuilder(Compilation compilation, INamedTypeSymbol aggregate, IReadOnlyList<(string Path, ITypeSymbol Type)> columns, IReadOnlyList<(string Path, bool IsNullable)> embeddeds)
{
    private static readonly (string Text, DerivedVerb Verb)[] Verbs =
    {
        ("Find", DerivedVerb.Find), ("Get", DerivedVerb.Find), ("Read", DerivedVerb.Find), ("Query", DerivedVerb.Find), ("Search", DerivedVerb.Find), ("Stream", DerivedVerb.Find),
        ("Count", DerivedVerb.Count), ("Exists", DerivedVerb.Exists), ("Delete", DerivedVerb.Delete), ("Remove", DerivedVerb.Delete),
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
        => new(method.Name, Signature(method, isPartial, isAsync: false), ParameterNames(method), "Query derivation failed for '" + method.Name + "': " + reason);

    private static (string Text, DerivedVerb Verb)? MatchVerb(string name)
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
        if (verb.Verb is DerivedVerb.Count or DerivedVerb.Exists && (limit is not null || distinct || orderBy is not null))
        {
            failure = "Count and Exists do not support Distinct, First, Top or OrderBy";
            return null;
        }
        if (predicate is null && verb.Verb == DerivedVerb.Find && subject.Length == 0 && orderBy is null)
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
        if (verb.Verb is DerivedVerb.Count or DerivedVerb.Exists or DerivedVerb.Delete && (special.Sort ?? special.Page ?? special.Limit) is not null)
        {
            failure = "Sort, PageRequest and Limit are supported only on Find methods";
            return null;
        }

        var predicates = new List<DerivedPredicate>();
        if (predicate is not null)
        {
            if (!ParsePredicates(predicate, values, predicates, out failure))
            {
                return null;
            }
        }
        else if (values.Count > 0)
        {
            failure = "parameter '" + values[0].Name + "' has no predicate in the method name";
            return null;
        }

        var orders = new List<DerivedOrder>();
        if (orderBy is not null && !ParseOrders(orderBy, orders, out failure))
        {
            return null;
        }

        var model = new DerivedMethodModel(
            method.Name,
            string.Empty,
            ParameterNames(method),
            null,
            verb.Verb,
            IsDistinct: distinct,
            Limit: limit,
            Lock: FindLockMode(method),
            Predicates: new EquatableArray<DerivedPredicate>(predicates.ToArray()),
            Orders: new EquatableArray<DerivedOrder>(orders.ToArray()),
            SortParameter: special.Sort,
            PageParameter: special.Page,
            LimitParameter: special.Limit,
            CancellationToken: special.CancellationToken);
        return verb.Verb == DerivedVerb.Find
            ? BuildFind(method, isPartial, model, out failure)
            : BuildScalar(method, isPartial, model, out failure);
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

    private bool ParsePredicates(string text, List<IParameterSymbol> values, List<DerivedPredicate> result, out string? failure)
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
            return false;
        }
        var expected = predicates.Sum(p => MethodNameQueryParser.ArgumentCount(p.Operator));
        if (expected != values.Count)
        {
            failure = "the name needs " + expected + " value parameter(s) but the method has " + values.Count;
            return false;
        }

        var position = 0;
        foreach (var predicate in predicates)
        {
            var column = FindColumn(string.Empty, predicate.PropName);
            if (column is not { } found)
            {
                failure = "property '" + predicate.PropName + "' not found on '" + aggregate.Name + "'";
                return false;
            }
            var arguments = values.GetRange(position, MethodNameQueryParser.ArgumentCount(predicate.Operator));
            position += arguments.Count;
            foreach (var argument in arguments)
            {
                if (!Accepts(found.Type, argument.Type, predicate.Operator))
                {
                    failure = "parameter '" + argument.Name + "' of type '" + argument.Type.ToDisplayString() + "' cannot be compared with '" + found.Path + "' of type '" + found.Type.ToDisplayString() + "'";
                    return false;
                }
            }
            var isString = found.Type.SpecialType == SpecialType.System_String;
            if (predicate.IgnoreCase && !isString)
            {
                failure = "IgnoreCase requires a string property, but '" + found.Path + "' is not a string";
                return false;
            }
            var isList = predicate.Operator is DerivedPredicateOperator.In or DerivedPredicateOperator.NotIn;
            result.Add(new DerivedPredicate(
                found.Path,
                predicate.Operator,
                predicate.IgnoreCase || (allIgnoreCase && isString),
                result.Count > 0 && predicate.Connector == MethodNameQueryParser.Conn.Or,
                new EquatableArray<DerivedArgument>(arguments.Select(a => new DerivedArgument(
                    a.Name,
                    // null を渡せないと宣言されている場合だけ、 IS NULL の SQL を省く
                    AggregateSymbols.IsNullable(a.Type) || (a.Type.IsReferenceType && a.Type.NullableAnnotation != NullableAnnotation.NotAnnotated),
                    isList ? AggregateSymbols.Display(ElementType(a.Type)!) : null)).ToArray())));
        }
        failure = null;
        return true;
    }

    private bool Accepts(ITypeSymbol column, ITypeSymbol argument, DerivedPredicateOperator op)
    {
        if (op is DerivedPredicateOperator.In or DerivedPredicateOperator.NotIn)
        {
            if (argument.SpecialType == SpecialType.System_String)
            {
                return false;
            }
            var element = ElementType(argument);
            return element is not null && IsComparable(column, element);
        }
        if (op is DerivedPredicateOperator.Like or DerivedPredicateOperator.NotLike or DerivedPredicateOperator.StartsWith
            or DerivedPredicateOperator.EndsWith or DerivedPredicateOperator.Contains or DerivedPredicateOperator.NotContains)
        {
            return column.SpecialType == SpecialType.System_String && argument.SpecialType == SpecialType.System_String;
        }
        return IsComparable(column, argument);
    }

    private static ITypeSymbol? ElementType(ITypeSymbol collection)
        => collection is IArrayTypeSymbol array
            ? array.ElementType
            : new[] { collection }.Concat(collection.AllInterfaces).OfType<INamedTypeSymbol>()
                .FirstOrDefault(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)?.TypeArguments[0];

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
    private bool ParseOrders(string text, List<DerivedOrder> orders, out string? failure)
    {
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
            // 同じ列の 2 回目以降は並び順に影響せず、 SQL Server では構文エラーになる
            if (!orders.Any(o => o.Path == match.Path))
            {
                orders.Add(new DerivedOrder(match.Path, descending));
            }
        }
        if (orders.Count == 0 || position < text.Length)
        {
            failure = "OrderBy '" + text.Substring(position) + "' does not match a property of '" + aggregate.Name + "'";
            return false;
        }
        failure = null;
        return true;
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

    private DerivedMethodModel? BuildFind(IMethodSymbol method, bool isPartial, DerivedMethodModel model, out string? failure)
    {
        var (result, isAsync) = UnwrapTask(method.ReturnType);
        if (result is null || result.SpecialType == SpecialType.System_Void)
        {
            failure = "a Find method must return the aggregate, a DTO, or a collection of them";
            return null;
        }
        var shape = Classify(result, out var element);
        if (element is not INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Interface } elementType || elementType.SpecialType != SpecialType.None)
        {
            failure = "return type '" + method.ReturnType.ToDisplayString() + "' is not supported";
            return null;
        }

        ProjectionModel? projection = null;
        if (!SymbolEqualityComparer.Default.Equals(elementType, aggregate))
        {
            projection = BuildProjection(elementType, out var hidden, out failure);
            if (projection is null)
            {
                return null;
            }
            if (model.IsDistinct && model.Lock != LockMode.None)
            {
                failure = "Distinct cannot be combined with [NullcoLock]";
                return null;
            }
            if (model.IsDistinct && hidden.Count > 0)
            {
                failure = "a distinct query must return every column of a nullable embedded object, but '" + hidden[0] + "' is not one of them";
                return null;
            }
            if (model.IsDistinct && model.Orders.FirstOrDefault(o => !projection.Paths.Contains(o.Path)) is { } unread)
            {
                failure = "a distinct query can be ordered only by the columns it returns, but '" + unread.Path + "' is not one of them";
                return null;
            }
        }

        var isPaged = shape is ResultShape.Page or ResultShape.Slice;
        if (isPaged && model.PageParameter is null)
        {
            failure = "a method returning Page<T> or Slice<T> needs a PageRequest parameter";
            return null;
        }
        if (isPaged && model.Limit is not null)
        {
            failure = "First and Top cannot be combined with Page<T> or Slice<T>";
            return null;
        }
        if (shape == ResultShape.Single && !AggregateSymbols.IsNullable(result) && result.NullableAnnotation == NullableAnnotation.NotAnnotated)
        {
            shape = ResultShape.RequiredSingle;
        }
        failure = null;
        return model with
        {
            Signature = Signature(method, isPartial, isAsync),
            Shape = shape,
            IsAsync = isAsync,
            // 主キーを含む行に重複は無いため、 集約そのものを返す場合の Distinct は意味を持たない
            IsDistinct = model.IsDistinct && projection is not null,
            Projection = projection,
        };
    }

    private static DerivedMethodModel? BuildScalar(IMethodSymbol method, bool isPartial, DerivedMethodModel model, out string? failure)
    {
        var (result, isAsync) = UnwrapTask(method.ReturnType);
        var isVoid = result is null || result.SpecialType == SpecialType.System_Void;
        var type = result?.SpecialType ?? SpecialType.System_Void;
        var isSupported = model.Verb switch
        {
            DerivedVerb.Count => type is SpecialType.System_Int32 or SpecialType.System_Int64,
            DerivedVerb.Exists => type is SpecialType.System_Boolean,
            _ => isVoid || type is SpecialType.System_Int32 or SpecialType.System_Int64 or SpecialType.System_Boolean,
        };
        if (!isSupported)
        {
            failure = model.Verb switch
            {
                DerivedVerb.Count => "a Count method must return int or long",
                DerivedVerb.Exists => "an Exists method must return bool",
                _ => "a Delete method must return void, int, long or bool",
            };
            return null;
        }
        failure = null;
        return model with
        {
            Signature = Signature(method, isPartial, isAsync),
            Shape = isVoid ? ResultShape.Void : type switch
            {
                SpecialType.System_Boolean => ResultShape.Bool,
                SpecialType.System_Int32 => ResultShape.Int,
                _ => ResultShape.Long,
            },
            IsAsync = isAsync,
        };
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

    /// <param name="hidden">埋め込みが null かどうかを調べるためだけに読む列。</param>
    private ProjectionModel? BuildProjection(INamedTypeSymbol type, out List<string> hidden, out string? failure)
    {
        var paths = new List<string>();
        hidden = new List<string>();
        return BuildProjectionType(type, string.Empty, paths, hidden, out failure) is { } root
            ? new ProjectionModel(new EquatableArray<string>(paths.ToArray()), root)
            : null;
    }

    /// <param name="prefix">埋め込みを読む場合の <c>ShipTo.</c> のような path。</param>
    private ProjectionTypeModel? BuildProjectionType(INamedTypeSymbol type, string prefix, List<string> paths, List<string> hidden, out string? failure)
    {
        var isInterface = type.TypeKind == TypeKind.Interface;
        List<(string Name, ITypeSymbol Type)> members;
        int argumentCount;
        ProjectionImplementationModel? implementation = null;
        if (isInterface)
        {
            if (ProjectionInterfaceAnalyzer.GetProperties(type, out failure) is not { } properties)
            {
                return null;
            }
            members = properties.Select(static p => (p.Name, p.Type)).ToList();
            argumentCount = members.Count;
            implementation = ProjectionInterfaceAnalyzer.CreateImplementation(type, properties);
        }
        else if (!TryGetDtoMembers(type, out members, out argumentCount, out failure))
        {
            return null;
        }

        var label = (isInterface ? "the interface member '" : "the DTO member '") + type.Name + ".";
        var models = new List<ProjectionMemberModel>();
        foreach (var (name, memberType) in members)
        {
            if (FindColumn(prefix, name) is { } column)
            {
                if (!SymbolEqualityComparer.Default.Equals(AggregateSymbols.StripNullable(column.Type), AggregateSymbols.StripNullable(memberType)))
                {
                    failure = label + name + "' has a different type from '" + aggregate.Name + "." + column.Path + "'";
                    return null;
                }
                hidden.Remove(column.Path);
                models.Add(new ProjectionMemberModel(name, AggregateSymbols.Display(memberType), ColumnIndex(column.Path), EntityModelBuilder.ToValue(memberType)));
                continue;
            }
            if (FindEmbedded(prefix, name) is not { } embedded)
            {
                failure = label + name + "' has no matching column on '" + aggregate.Name + "'"
                    + (prefix.Length == 0 && AggregateSymbols.GetProperties(aggregate).Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                        ? " (a projection cannot read child tables or unmapped properties)"
                        : string.Empty);
                return null;
            }
            if (AggregateSymbols.StripNullable(memberType) is not INamedTypeSymbol { TypeKind: TypeKind.Interface or TypeKind.Class or TypeKind.Struct, SpecialType: SpecialType.None } nestedType)
            {
                failure = label + name + "' must be an interface, class or struct because '" + aggregate.Name + "." + embedded.Path + "' is an embedded object";
                return null;
            }
            if (embedded.IsNullable && !AggregateSymbols.IsNullable(memberType) && (memberType.IsValueType || memberType.NullableAnnotation == NullableAnnotation.NotAnnotated))
            {
                failure = label + name + "' must be nullable because '" + aggregate.Name + "." + embedded.Path + "' can be null";
                return null;
            }
            if (BuildProjectionType(nestedType, embedded.Path + ".", paths, hidden, out failure) is not { } nested)
            {
                return null;
            }
            var nullColumns = new List<int>();
            if (embedded.IsNullable)
            {
                // 一部の列だけで判断すると、 集約では null でない埋め込みが null になることがある
                foreach (var (path, _) in columns.Where(c => c.Path.StartsWith(embedded.Path + ".", StringComparison.Ordinal)))
                {
                    if (!paths.Contains(path))
                    {
                        hidden.Add(path);
                    }
                    nullColumns.Add(ColumnIndex(path));
                }
            }
            models.Add(new ProjectionMemberModel(name, AggregateSymbols.Display(memberType), Nested: nested, NullColumns: new EquatableArray<int>(nullColumns.ToArray())));
        }
        if (models.Count == 0)
        {
            failure = "the DTO '" + type.Name + "' has no members to read";
            return null;
        }
        failure = null;
        return new ProjectionTypeModel(AggregateSymbols.Display(type), argumentCount, new EquatableArray<ProjectionMemberModel>(models.ToArray()), implementation);

        int ColumnIndex(string path)
        {
            var index = paths.IndexOf(path);
            if (index < 0)
            {
                index = paths.Count;
                paths.Add(path);
            }
            return index;
        }
    }

    /// <summary>constructor の引数を先頭に、 残りの書き込めるプロパティを後ろに並べる。</summary>
    private static bool TryGetDtoMembers(INamedTypeSymbol dto, out List<(string Name, ITypeSymbol Type)> members, out int argumentCount, out string? failure)
    {
        members = new List<(string Name, ITypeSymbol Type)>();
        argumentCount = 0;
        var constructor = dto.InstanceConstructors
            .Where(c => c.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal
                && !(c.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(c.Parameters[0].Type, dto)))
            .OrderByDescending(c => c.Parameters.Length)
            .FirstOrDefault();
        if (constructor is null || dto.IsAbstract)
        {
            failure = "the DTO '" + dto.Name + "' has no accessible constructor";
            return false;
        }
        members.AddRange(constructor.Parameters.Select(static p => (p.Name, p.Type)));
        argumentCount = members.Count;
        foreach (var property in AggregateSymbols.GetProperties(dto))
        {
            if (property.SetMethod is { DeclaredAccessibility: Accessibility.Public or Accessibility.Internal }
                && !members.Any(m => string.Equals(m.Name, property.Name, StringComparison.OrdinalIgnoreCase)))
            {
                members.Add((property.Name, property.Type));
            }
        }
        failure = null;
        return true;
    }

    private (string Path, ITypeSymbol Type)? FindColumn(string prefix, string name)
    {
        foreach (var column in columns)
        {
            if (Matches(column.Path, prefix, name))
            {
                return column;
            }
        }
        return null;
    }

    private (string Path, bool IsNullable)? FindEmbedded(string prefix, string name)
    {
        foreach (var embedded in embeddeds)
        {
            if (Matches(embedded.Path, prefix, name))
            {
                return embedded;
            }
        }
        return null;
    }

    private static bool Matches(string path, string prefix, string name)
        => path.StartsWith(prefix, StringComparison.Ordinal)
            && string.Equals(path.Substring(prefix.Length).Replace(".", string.Empty), name, StringComparison.OrdinalIgnoreCase);

    private static LockMode FindLockMode(IMethodSymbol method)
        => AggregateSymbols.FindAttribute(method.GetAttributes(), "Lock") is { ConstructorArguments.Length: 1 } attribute
            ? attribute.ConstructorArguments[0].Value is 1 ? LockMode.PessimisticRead : LockMode.PessimisticWrite
            : LockMode.None;

    private static EquatableArray<string> ParameterNames(IMethodSymbol method) => new(method.Parameters.Select(static p => p.Name).ToArray());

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
