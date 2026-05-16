using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Nullco.Parsing;

/// <summary>
/// Single source of truth for "which TypeDeclarationSyntax is a candidate Repository class".
/// Shared by the generator's attributed-method pipeline and the QueryDerivationParser.
/// </summary>
internal static class RepositoryCandidate
{
    /// <summary>
    /// True if <paramref name="method"/> carries at least one attribute (any namespace).
    /// </summary>
    public static bool HasAnyAttribute(MethodDeclarationSyntax method)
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
    /// True if <paramref name="method"/> has the partial modifier.
    /// </summary>
    public static bool IsPartial(MethodDeclarationSyntax method)
    {
        foreach (var token in method.Modifiers)
        {
            if (token.IsKind(SyntaxKind.PartialKeyword))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Generator-side predicate: any method in the type either carries an attribute
    /// (potential [NullcoQuery]/[NullcoQueryFile]) or is partial (potential Query Derivation target).
    /// Includes structs because NULL002 (class-not-partial) must still fire for them.
    /// </summary>
    public static bool IsCandidateForGenerator(SyntaxNode node)
    {
        if (node is not TypeDeclarationSyntax decl)
        {
            return false;
        }
        if (decl is not (ClassDeclarationSyntax or StructDeclarationSyntax or RecordDeclarationSyntax))
        {
            return false;
        }
        foreach (var member in decl.Members)
        {
            if (member is not MethodDeclarationSyntax method)
            {
                continue;
            }
            if (method.AttributeLists.Count > 0 || IsPartial(method))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Derivation-side predicate: at least one partial method without attributes
    /// (the strict subset of derivation candidates). Structs are out of scope.
    /// </summary>
    public static bool IsCandidateForDerivation(SyntaxNode node)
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
                && IsPartial(method)
                && !HasAnyAttribute(method))
            {
                return true;
            }
        }
        return false;
    }
}
