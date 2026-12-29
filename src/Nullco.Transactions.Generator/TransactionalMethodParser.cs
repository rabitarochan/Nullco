using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Nullco.Models;
using Nullco.Parsing;

namespace Nullco.Transactions.Generator;

internal static class TransactionalMethodParser
{
    public static TransactionalMethodModel Parse(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken)
    {
        var method = (IMethodSymbol)context.TargetSymbol;
        var declaration = (MethodDeclarationSyntax)context.TargetNode;
        var compilation = context.SemanticModel.Compilation;
        var attribute = context.Attributes[0];
        var name = LocationInfo.CreateFrom(declaration.Identifier.GetLocation());
        var diagnostics = new List<DiagnosticInfo>();

        void Report(DiagnosticDescriptor descriptor, params string[] arguments)
            => diagnostics.Add(new DiagnosticInfo(descriptor, name, new EquatableArray<string>(arguments)));

        var hasBody = declaration.Body is not null || declaration.ExpressionBody is not null || method.PartialImplementationPart is not null;
        var body = TransactionalMethod.FindBody(method);
        var isAsync = IsTask(method.ReturnType);
        if (!declaration.Modifiers.Any(SyntaxKind.PartialKeyword) || hasBody)
        {
            Report(TransactionDiagnostics.MustBePartial, method.Name, TransactionalMethod.BodyName(method.Name));
        }
        else if (FindUnknownEnd(method, body, isAsync, cancellationToken) is { } reason)
        {
            Report(TransactionDiagnostics.EndUnknown, method.Name, reason);
        }
        else if (body is null)
        {
            Report(TransactionDiagnostics.BodyNotFound, method.Name, ExpectedBody(method, declaration, isAsync));
        }

        var manager = ResolveManager(method, declaration, compilation, NamedValue(attribute, "On") as string, out var managerProblem);
        if (managerProblem is not null)
        {
            Report(TransactionDiagnostics.ManagerUnresolved, method.Name, managerProblem);
        }

        var noRollbackFor = new List<string>();
        foreach (var type in NamedTypes(attribute, "NoRollbackFor"))
        {
            if (compilation.GetTypeByMetadataName("System.Exception") is { } exception && compilation.HasImplicitConversion(type, exception))
            {
                noRollbackFor.Add(TransactionalMethod.Display(type));
            }
            else
            {
                Report(TransactionDiagnostics.NotAnException, type.ToDisplayString());
            }
        }

        return new TransactionalMethodModel(
            method.ContainingNamespace.IsGlobalNamespace ? string.Empty : method.ContainingNamespace.ToDisplayString(),
            QualifiedName(method.ContainingType),
            TypeDeclarations(method.ContainingType),
            ReservedNamesCollector.Collect(method.ContainingType),
            Signature(method, declaration, isAsync),
            manager ?? string.Empty,
            BodyCall(method),
            isAsync,
            method.ReturnsVoid ? null
                : !isAsync ? TransactionalMethod.Display(method.ReturnType)
                : ((INamedTypeSymbol)method.ReturnType).TypeArguments.FirstOrDefault() is { } result ? TransactionalMethod.Display(result) : null,
            method.Parameters.FirstOrDefault(static p => p.RefKind == RefKind.None && p.Type.ToDisplayString() == "System.Threading.CancellationToken") is { } token
                ? TransactionalMethod.Identifier(token.Name)
                : null,
            EnumMember(compilation, "Nullco.Transactions.Propagation", NamedValue(attribute, "Propagation") ?? 0),
            EnumMember(compilation, "System.Data.IsolationLevel", NamedValue(attribute, "IsolationLevel") ?? -1),
            new EquatableArray<string>(noRollbackFor.ToArray()),
            new EquatableArray<string>(method.Parameters.Select(static p => p.Name).Concat([manager ?? string.Empty]).ToArray()),
            new EquatableArray<DiagnosticInfo>(diagnostics.ToArray()));
    }

    private static bool IsTask(ITypeSymbol type)
        => type is INamedTypeSymbol { Name: "Task" or "ValueTask" } named
            && named.ContainingNamespace.ToDisplayString() == "System.Threading.Tasks";

    /// <summary>メソッドが戻った時点で処理が終わっていない形なら、 その理由。 commit が早すぎることになる。</summary>
    private static string? FindUnknownEnd(IMethodSymbol method, IMethodSymbol? body, bool isAsync, CancellationToken cancellationToken)
    {
        if (method.ReturnsByRef || method.ReturnsByRefReadonly)
        {
            return "it returns a reference";
        }
        if (method.ReturnType.OriginalDefinition.ToDisplayString() is "System.Collections.Generic.IAsyncEnumerable<T>" or "System.Collections.Generic.IAsyncEnumerator<T>")
        {
            return "the caller reads the sequence after the method returns; return a list instead";
        }
        if (!isAsync && !method.ReturnsVoid && IsAwaitable(method.ReturnType))
        {
            return "only Task, Task<T>, ValueTask and ValueTask<T> are supported as asynchronous return types";
        }
        if (body is null)
        {
            return null;
        }
        if (body is { IsAsync: true, ReturnsVoid: true })
        {
            return "its body is async void, which nobody can wait for; return Task instead";
        }
        var isIterator = body.DeclaringSyntaxReferences
            .SelectMany(r => r.GetSyntax(cancellationToken).DescendantNodes(static n => n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)))
            .Any(static n => n is YieldStatementSyntax);
        return isIterator ? "its body uses yield, so it runs after the method returns; return a list instead" : null;
    }

    private static bool IsAwaitable(ITypeSymbol type)
        => type.GetMembers("GetAwaiter").OfType<IMethodSymbol>().Any(static m => m.Parameters.IsEmpty)
            || type.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.AsyncMethodBuilderAttribute");

    /// <summary>field とプロパティを先に探し、 無ければ primary constructor の引数を使う。 field に入れた引数を二重に数えないため。</summary>
    private static string? ResolveManager(IMethodSymbol method, MethodDeclarationSyntax declaration, Compilation compilation, string? on, out string? problem)
    {
        var type = method.ContainingType;
        var members = new List<string>();
        for (var current = type; current is not null; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                var memberType = member switch
                {
                    IFieldSymbol { IsImplicitlyDeclared: false } field => field.Type,
                    IPropertySymbol { IsIndexer: false, GetMethod: not null } property => property.Type,
                    _ => null,
                };
                if (IsManager(memberType)
                    && (member.IsStatic || !method.IsStatic)
                    && compilation.IsSymbolAccessibleWithin(member, type)
                    && !members.Contains(member.Name))
                {
                    members.Add(member.Name);
                }
            }
        }
        var parameters = method.IsStatic
            ? []
            : type.InstanceConstructors
                .Where(static c => c.DeclaringSyntaxReferences.Any(static r => r.GetSyntax() is TypeDeclarationSyntax))
                .SelectMany(static c => c.Parameters)
                .Where(static p => IsManager(p.Type))
                .Select(static p => p.Name)
                .ToList();

        problem = null;
        if (on is not null)
        {
            if (members.Contains(on) || parameters.Contains(on))
            {
                return TransactionalMethod.Identifier(on);
            }
            problem = $"'{on}' is not a DbTransactionManager field, property or primary constructor parameter of '{type.Name}'";
            return null;
        }
        var candidates = members.Count > 0 ? members : parameters;
        if (candidates.Count == 1)
        {
            return TransactionalMethod.Identifier(candidates[0]);
        }
        problem = candidates.Count == 0
            ? $"'{type.Name}' has no field, property or primary constructor parameter of type DbTransactionManager"
            : $"'{type.Name}' has {string.Join(", ", candidates)}; choose one with On = nameof(...)";
        return null;
    }

    private static bool IsManager(ITypeSymbol? type)
        => type?.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString() == TransactionalMethod.ManagerName;

    /// <summary>partial メソッドの宣言側と実装側は、 修飾子、 戻り値、 引数、 型引数の制約が同じでなければならない。</summary>
    private static string Signature(IMethodSymbol method, MethodDeclarationSyntax declaration, bool isAsync)
    {
        var modifiers = declaration.Modifiers
            .Where(static m => !m.IsKind(SyntaxKind.PartialKeyword) && !m.IsKind(SyntaxKind.AsyncKeyword))
            .Select(static m => m.Text + " ");
        var parameters = method.Parameters.Select(static p =>
            (p.ScopedKind != ScopedKind.None && p.RefKind != RefKind.Out && !p.IsParams ? "scoped " : string.Empty)
            + TransactionalMethod.Modifier(p) + TransactionalMethod.Display(p.Type) + " " + TransactionalMethod.Identifier(p.Name));
        return string.Concat(modifiers) + (isAsync ? "async " : string.Empty) + "partial "
            + TransactionalMethod.Display(method.ReturnType) + " " + TransactionalMethod.Identifier(method.Name) + TransactionalMethod.TypeParameters(method.TypeParameters)
            + "(" + string.Join(", ", parameters) + ")"
            + string.Concat(method.TypeParameters.Select(Constraints));
    }

    private static string Constraints(ITypeParameterSymbol parameter)
    {
        var constraints = new List<string>();
        if (parameter.HasUnmanagedTypeConstraint) constraints.Add("unmanaged");
        else if (parameter.HasValueTypeConstraint) constraints.Add("struct");
        else if (parameter.HasReferenceTypeConstraint) constraints.Add(parameter.ReferenceTypeConstraintNullableAnnotation == NullableAnnotation.Annotated ? "class?" : "class");
        else if (parameter.HasNotNullConstraint) constraints.Add("notnull");
        constraints.AddRange(parameter.ConstraintTypes.Select(TransactionalMethod.Display));
        if (parameter.HasConstructorConstraint) constraints.Add("new()");
        if (parameter.AllowsRefLikeType) constraints.Add("allows ref struct");
        return constraints.Count == 0 ? string.Empty : " where " + TransactionalMethod.Identifier(parameter.Name) + " : " + string.Join(", ", constraints);
    }

    private static string BodyCall(IMethodSymbol method)
    {
        var arguments = method.Parameters.Select(static p => p.RefKind switch
        {
            RefKind.None => string.Empty,
            RefKind.Out => "out ",
            RefKind.Ref => "ref ",
            _ => "in ",
        } + TransactionalMethod.Identifier(p.Name));
        return TransactionalMethod.BodyName(method.Name) + TransactionalMethod.TypeParameters(method.TypeParameters) + "(" + string.Join(", ", arguments) + ")";
    }

    /// <summary>そのまま書き写せるよう、 利用者が書いた型の表記を使う。</summary>
    private static string ExpectedBody(IMethodSymbol method, MethodDeclarationSyntax declaration, bool isAsync)
    {
        var parameters = declaration.ParameterList.Parameters.Select(static p => p.WithDefault(null).WithAttributeLists(default).NormalizeWhitespace().ToString());
        return (method.IsStatic ? "static " : string.Empty) + (isAsync ? "async " : string.Empty) + declaration.ReturnType + " "
            + TransactionalMethod.BodyName(method.Name) + declaration.TypeParameterList + "(" + string.Join(", ", parameters) + ")";
    }

    private static EquatableArray<string> TypeDeclarations(INamedTypeSymbol type)
    {
        var declarations = new List<string>();
        for (var current = type; current is not null; current = current.ContainingType)
        {
            var keyword = current switch
            {
                { TypeKind: TypeKind.Interface } => "interface",
                { TypeKind: TypeKind.Struct, IsRecord: true } => "record struct",
                { TypeKind: TypeKind.Struct } => "struct",
                { IsRecord: true } => "record",
                _ => "class",
            };
            declarations.Insert(0, "partial " + keyword + " " + TransactionalMethod.Identifier(current.Name) + TransactionalMethod.TypeParameters(current.TypeParameters));
        }
        return new EquatableArray<string>(declarations.ToArray());
    }

    private static string QualifiedName(INamedTypeSymbol type)
    {
        var name = type.Arity == 0 ? type.Name : type.Name + "_" + type.Arity.ToString(CultureInfo.InvariantCulture);
        return type.ContainingType is { } outer ? QualifiedName(outer) + "." + name : name;
    }

    private static object? NamedValue(AttributeData attribute, string name)
        => attribute.NamedArguments.FirstOrDefault(a => a.Key == name).Value is { Kind: not TypedConstantKind.Array and not TypedConstantKind.Error } constant ? constant.Value : null;

    private static IEnumerable<ITypeSymbol> NamedTypes(AttributeData attribute, string name)
        => attribute.NamedArguments.FirstOrDefault(a => a.Key == name).Value is { Kind: TypedConstantKind.Array, IsNull: false } constant
            ? constant.Values.Select(static v => v.Value).OfType<ITypeSymbol>()
            : [];

    private static string EnumMember(Compilation compilation, string enumName, object value)
        => compilation.GetTypeByMetadataName(enumName)?.GetMembers().OfType<IFieldSymbol>().FirstOrDefault(f => Equals(f.ConstantValue, value)) is { } member
            ? "global::" + enumName + "." + member.Name
            : "(global::" + enumName + ")(" + System.Convert.ToString(value, CultureInfo.InvariantCulture) + ")";
}
