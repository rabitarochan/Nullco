using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Nullco.Models;

namespace Nullco.Parsing;

internal static class ReservedNamesCollector
{
    /// <summary>global namespace の class は using を閉じ込める場所が無く、 型名を短くしないため null を返す。</summary>
    public static ReservedNames? Collect(INamedTypeSymbol repository)
    {
        if (repository.ContainingNamespace is not { IsGlobalNamespace: false } ns)
        {
            return null;
        }
        var members = new SortedSet<string>(StringComparer.Ordinal);
        for (var scope = repository; scope is not null; scope = scope.ContainingType)
        {
            AddMembers(scope, members);
        }

        var types = new SortedSet<string>(ns.GetMembers().Select(static m => m.Name), StringComparer.Ordinal);
        var shadowed = new SortedSet<string>(StringComparer.Ordinal);
        for (var outer = ns; outer is { IsGlobalNamespace: false }; outer = outer.ContainingNamespace)
        {
            foreach (var root in new[] { "System", "Nullco" })
            {
                if (outer.GetMembers(root).Any())
                {
                    shadowed.Add(root);
                }
            }
        }
        return new ReservedNames(ToArray(members), ToArray(types), ToArray(shadowed));
    }

    private static void AddMembers(INamedTypeSymbol scope, SortedSet<string> members)
    {
        for (var type = scope; type is not null && type.SpecialType != SpecialType.System_Object; type = type.BaseType)
        {
            members.UnionWith(type.TypeParameters.Select(static p => p.Name));
            foreach (var member in type.GetMembers())
            {
                if (member.CanBeReferencedByName)
                {
                    members.Add(member.Name);
                }
                if (member is IMethodSymbol method)
                {
                    members.UnionWith(method.Parameters.Select(static p => p.Name));
                }
            }
        }
    }

    private static EquatableArray<string> ToArray(SortedSet<string> names) => new(names.ToArray());
}
