using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Nullco.Models;
using Nullco.Parsing;

namespace Nullco.Transactions.Generator;

internal static class TransactionalClassParser
{
    /// <summary>属性 1 つごとに呼ばれる。 class の最初の属性で全体を解析し、 残りの属性では null を返す。</summary>
    public static TransactionalClassModel? Parse(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken)
    {
        if (context.TargetSymbol is not IMethodSymbol target || target.ContainingType is not { } type)
        {
            return null;
        }
        var diagnostics = new List<DiagnosticInfo>();
        void Report(DiagnosticDescriptor descriptor, ISymbol symbol, params string[] arguments)
            => diagnostics.Add(new DiagnosticInfo(descriptor, symbol.Locations.FirstOrDefault() is { } location ? LocationInfo.CreateFrom(location) : null, new EquatableArray<string>(arguments)));

        var isMethod = TransactionalClass.IsMethod(target);
        var methods = TransactionalClass.TransactionalMethods(type).ToList();
        if (isMethod && !SymbolEqualityComparer.Default.Equals(target.PartialDefinitionPart ?? target, methods.FirstOrDefault()))
        {
            return null;
        }

        var compilation = context.SemanticModel.Compilation;
        var interfaces = TransactionalClass.Interfaces(type);
        var direct = TransactionalClass.DirectInterfaces(interfaces);
        var usedNames = interfaces.SelectMany(static i => i.GetMembers()).SelectMany(static m => Parameters(m)).Select(static p => p.Name).Distinct().ToArray();
        string Field(string name)
        {
            while (usedNames.Contains(name)) name = "_" + name;
            return name;
        }
        var inner = Field("_inner");
        var members = new List<TransactionalMember>();
        var wrapped = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        if (!isMethod)
        {
            Report(TransactionDiagnostics.NotAnInterfaceMethod, target, target.Name, type.Name);
        }
        else if (FindProblem(type, interfaces) is { } problem)
        {
            Report(TransactionDiagnostics.CannotWrap, target, type.Name, problem);
        }
        else
        {
            foreach (var member in interfaces.SelectMany(static i => i.GetMembers()).Where(IsInstanceMember))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var implementation = type.FindImplementationForInterfaceMember(member);
                // class のメソッドとして呼べるなら、 生成コードを読みやすくするため cast を省く
                var receiver = implementation is { DeclaredAccessibility: Accessibility.Public, ContainingType.TypeKind: TypeKind.Class } && implementation.Name == member.Name
                    ? inner
                    : "((" + TransactionalClass.Display(member.ContainingType) + ")" + inner + ")";
                var transactional = implementation is IMethodSymbol m && methods.Contains(m, SymbolEqualityComparer.Default) ? m : null;
                if (transactional is not null) wrapped.Add(transactional);
                members.Add(member switch
                {
                    IMethodSymbol method => CreateMethod(method, receiver, transactional, compilation),
                    IPropertySymbol property => new TransactionalMember(Property(property, receiver), null),
                    _ => new TransactionalMember(Event((IEventSymbol)member, receiver), null),
                });
            }
        }
        foreach (var method in isMethod ? methods : [])
        {
            if (diagnostics.All(static d => d.Descriptor != TransactionDiagnostics.CannotWrap) && !wrapped.Contains(method))
            {
                Report(TransactionDiagnostics.NotAnInterfaceMethod, method, method.Name, type.Name);
            }
            else if (FindUnknownEnd(method, cancellationToken) is { } reason)
            {
                Report(TransactionDiagnostics.EndUnknown, method, method.Name, reason);
            }
            foreach (var excluded in NoRollbackFor(method).Where(t => !IsException(t, compilation)))
            {
                Report(TransactionDiagnostics.NotAnException, method, excluded.ToDisplayString());
            }
        }

        var reserved = ReservedNamesCollector.Collect(type) is { } names
            ? names with { Members = new EquatableArray<string>(names.Members.Union(usedNames).ToArray()) }
            : (ReservedNames?)null;
        return new TransactionalClassModel(
            type.ContainingNamespace.IsGlobalNamespace ? string.Empty : type.ContainingNamespace.ToDisplayString(),
            TransactionalClass.Name(type),
            TransactionalClass.Display(type),
            direct.Add(type).All(IsPublic) ? "public" : "internal",
            reserved,
            inner,
            Field("_transactions"),
            compilation.GetTypeByMetadataName(TransactionalClass.InjectionNamespace + ".ServiceCollectionServiceExtensions") is not null,
            new EquatableArray<string>(direct.Select(TransactionalClass.Display).ToArray()),
            new EquatableArray<TransactionalMember>(members.ToArray()),
            new EquatableArray<DiagnosticInfo>(diagnostics.ToArray()));
    }

    /// <summary>class の外側に別の class を作れない理由。</summary>
    private static string? FindProblem(INamedTypeSymbol type, ImmutableArray<INamedTypeSymbol> interfaces)
    {
        if (type.TypeKind != TypeKind.Class) return "the attribute belongs on the method of a class, not of an interface or a struct";
        if (type.IsAbstract) return "it is abstract or static; put the attribute in the class that is created";
        for (var current = type; current is not null; current = current.ContainingType)
        {
            if (current.Arity > 0) return "generic classes are not supported; call DbTransactionManager.RunAsync instead";
        }
        if (interfaces.IsEmpty) return "it implements no interface for its callers to use; add one, or call DbTransactionManager.RunAsync instead";
        if (interfaces.Add(type).FirstOrDefault(static t => !IsAccessible(t)) is { } hidden) return $"generated code cannot access '{hidden.Name}'; make it internal or public";
        foreach (var member in interfaces.SelectMany(static i => i.GetMembers()))
        {
            var isSupported = member switch
            {
                _ when member.IsStatic || member.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal) => !member.IsAbstract,
                IMethodSymbol method => !method.ReturnsByRef && !method.ReturnsByRefReadonly,
                IPropertySymbol property => property is { ReturnsByRef: false, ReturnsByRefReadonly: false, SetMethod: not { IsInitOnly: true } },
                _ => true,
            };
            if (!isSupported)
            {
                return $"'{member.ContainingType.Name}.{member.Name}' is static, protected, init-only or returns a reference, which the wrapper cannot forward";
            }
        }
        return null;
    }

    private static bool IsAccessible(INamedTypeSymbol type)
        => !type.IsFileLocal
            && type.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal
            && (type.ContainingType is null || IsAccessible(type.ContainingType))
            && type.TypeArguments.OfType<INamedTypeSymbol>().All(IsAccessible);

    private static bool IsPublic(INamedTypeSymbol type)
        => type.DeclaredAccessibility == Accessibility.Public
            && (type.ContainingType is null || IsPublic(type.ContainingType))
            && type.TypeArguments.OfType<INamedTypeSymbol>().All(IsPublic);

    private static bool IsInstanceMember(ISymbol member)
        => member is { IsStatic: false, DeclaredAccessibility: Accessibility.Public or Accessibility.Internal }
            and (IMethodSymbol { MethodKind: MethodKind.Ordinary } or IPropertySymbol or IEventSymbol);

    private static ImmutableArray<IParameterSymbol> Parameters(ISymbol member) => member switch
    {
        IMethodSymbol method => method.Parameters,
        IPropertySymbol property => property.Parameters,
        _ => [],
    };

    /// <summary>メソッドが戻った時点で処理が終わっていない形なら、 その理由。 commit が早すぎることになる。</summary>
    private static string? FindUnknownEnd(IMethodSymbol method, CancellationToken cancellationToken)
    {
        if (method.ReturnType.OriginalDefinition.ToDisplayString() is "System.Collections.Generic.IAsyncEnumerable<T>" or "System.Collections.Generic.IAsyncEnumerator<T>")
        {
            return "the caller reads the sequence after the method returns; return a list instead";
        }
        if (IsTask(method.ReturnType))
        {
            return method.Parameters.Any(static p => p.RefKind != RefKind.None || p.Type.IsRefLikeType)
                ? "an asynchronous method with a ref, in or out parameter, or a span, cannot be wrapped"
                : null;
        }
        if (!method.ReturnsVoid && IsAwaitable(method.ReturnType))
        {
            return "only Task, Task<T>, ValueTask and ValueTask<T> are supported as asynchronous return types";
        }
        if (method is { IsAsync: true, ReturnsVoid: true })
        {
            return "it is async void, which nobody can wait for; return Task instead";
        }
        var isIterator = method.DeclaringSyntaxReferences
            .Concat(method.PartialImplementationPart?.DeclaringSyntaxReferences ?? [])
            .SelectMany(r => r.GetSyntax(cancellationToken).DescendantNodes(static n => n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)))
            .Any(static n => n is YieldStatementSyntax);
        return isIterator ? "it uses yield, so its body runs after the method returns; return a list instead" : null;
    }

    private static bool IsTask(ITypeSymbol type)
        => type is INamedTypeSymbol { Name: "Task" or "ValueTask" } named
            && named.ContainingNamespace.ToDisplayString() == "System.Threading.Tasks";

    private static bool IsAwaitable(ITypeSymbol type)
        => type.GetMembers("GetAwaiter").OfType<IMethodSymbol>().Any(static m => m.Parameters.IsEmpty)
            || type.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.AsyncMethodBuilderAttribute");

    private static TransactionalMember CreateMethod(IMethodSymbol method, string receiver, IMethodSymbol? transactional, Compilation compilation)
    {
        var typeParameters = method.TypeParameters.IsEmpty ? string.Empty : "<" + string.Join(", ", method.TypeParameters.Select(static p => TransactionalClass.Identifier(p.Name))) + ">";
        var isAsync = transactional is not null && IsTask(method.ReturnType);
        var declaration = (isAsync ? "async " : string.Empty) + TransactionalClass.Display(method.ReturnType) + " " + ExplicitName(method, TransactionalClass.Identifier(method.Name))
            + typeParameters + "(" + Declare(method.Parameters) + ")" + string.Concat(method.TypeParameters.Select(p => NullableConstraint(p, method)));
        var call = receiver + "." + TransactionalClass.Identifier(method.Name) + typeParameters + "(" + Pass(method.Parameters) + ")";
        if (transactional is null)
        {
            return new TransactionalMember(declaration + " => " + call + ";", null);
        }
        var token = method.Parameters.FirstOrDefault(static p => p.RefKind == RefKind.None && p.Type.ToDisplayString() == "System.Threading.CancellationToken");
        var result = method.ReturnsVoid ? null : isAsync ? ((INamedTypeSymbol)method.ReturnType).TypeArguments.FirstOrDefault() : method.ReturnType;
        return new TransactionalMember(declaration, new TransactionalCall(
            call,
            isAsync,
            result is null ? null : TransactionalClass.Display(result),
            token is null ? null : TransactionalClass.Identifier(token.Name),
            new EquatableArray<string>(NoRollbackFor(transactional).Where(t => IsException(t, compilation)).Select(TransactionalClass.Display).ToArray()),
            new EquatableArray<string>(method.Parameters.Select(static p => p.Name).ToArray())));
    }

    private static string Property(IPropertySymbol property, string receiver)
    {
        var target = property.IsIndexer ? receiver + "[" + Pass(property.Parameters) + "]" : receiver + "." + TransactionalClass.Identifier(property.Name);
        return TransactionalClass.Display(property.Type) + " "
            + (property.IsIndexer ? ExplicitName(property, "this") + "[" + Declare(property.Parameters) + "]" : ExplicitName(property, TransactionalClass.Identifier(property.Name)))
            + " { " + (property.GetMethod is null ? string.Empty : "get => " + target + "; ")
            + (property.SetMethod is null ? string.Empty : "set => " + target + " = value; ") + "}";
    }

    private static string Event(IEventSymbol @event, string receiver)
    {
        var name = TransactionalClass.Identifier(@event.Name);
        return "event " + TransactionalClass.Display(@event.Type) + " " + ExplicitName(@event, name)
            + " { add => " + receiver + "." + name + " += value; remove => " + receiver + "." + name + " -= value; }";
    }

    private static string ExplicitName(ISymbol member, string name) => TransactionalClass.Display(member.ContainingType) + "." + name;

    private static string Declare(ImmutableArray<IParameterSymbol> parameters) => string.Join(", ", parameters.Select(static p =>
        (p.ScopedKind != ScopedKind.None && p.RefKind != RefKind.Out && !p.IsParams ? "scoped " : string.Empty)
        + p.RefKind switch
        {
            RefKind.None => string.Empty,
            RefKind.In => "in ",
            RefKind.Ref => "ref ",
            RefKind.Out => "out ",
            _ => "ref readonly ",
        }
        + TransactionalClass.Display(p.Type) + " " + TransactionalClass.Identifier(p.Name)));

    private static string Pass(ImmutableArray<IParameterSymbol> parameters) => string.Join(", ", parameters.Select(static p => p.RefKind switch
    {
        RefKind.None => string.Empty,
        RefKind.Out => "out ",
        RefKind.Ref => "ref ",
        _ => "in ",
    } + TransactionalClass.Identifier(p.Name)));

    /// <summary>
    /// 明示的な実装は型引数の制約を引き継ぐため、 書かなくてよい。
    /// ただし <c>T?</c> は、 class か default を書かないと <c>Nullable&lt;T&gt;</c> と解釈される。
    /// </summary>
    private static string NullableConstraint(ITypeParameterSymbol parameter, IMethodSymbol method)
    {
        if (parameter.HasValueTypeConstraint || !method.Parameters.Select(static p => p.Type).Append(method.ReturnType).Any(t => UsesNullable(t, parameter)))
        {
            return string.Empty;
        }
        return " where " + TransactionalClass.Identifier(parameter.Name) + " : " + (parameter.IsReferenceType ? "class" : "default");
    }

    private static bool UsesNullable(ITypeSymbol type, ITypeParameterSymbol parameter) => type switch
    {
        ITypeParameterSymbol p => p.NullableAnnotation == NullableAnnotation.Annotated && SymbolEqualityComparer.Default.Equals(p, parameter),
        IArrayTypeSymbol array => UsesNullable(array.ElementType, parameter),
        INamedTypeSymbol named => named.TypeArguments.Any(a => UsesNullable(a, parameter)),
        _ => false,
    };

    private static IEnumerable<ITypeSymbol> NoRollbackFor(IMethodSymbol method)
        => TransactionalClass.FindAttribute(method)!.NamedArguments.FirstOrDefault(static a => a.Key == "NoRollbackFor").Value is { Kind: TypedConstantKind.Array, IsNull: false } constant
            ? constant.Values.Select(static v => v.Value).OfType<ITypeSymbol>()
            : [];

    private static bool IsException(ITypeSymbol type, Compilation compilation)
        => compilation.GetTypeByMetadataName("System.Exception") is { } exception && compilation.HasImplicitConversion(type, exception);
}
