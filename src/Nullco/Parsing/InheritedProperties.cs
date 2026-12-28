using Microsoft.CodeAnalysis;
using System.Collections.Generic;

namespace Nullco.Parsing;

internal static class InheritedProperties
{
    /// <summary>
    /// 基底クラスから継承したものを含む property。 基底クラスのものを先に返し、 override や new で隠されたものは派生側だけを返す。
    /// indexer と static は含めない。
    /// </summary>
    public static List<IPropertySymbol> Get(INamedTypeSymbol type)
    {
        var levels = new Stack<INamedTypeSymbol>();
        for (INamedTypeSymbol? current = type; current is not null && current.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType); current = current.BaseType)
        {
            levels.Push(current);
        }
        var properties = new List<IPropertySymbol>();
        foreach (var level in levels)
        {
            foreach (var member in level.GetMembers())
            {
                if (member is not IPropertySymbol { IsStatic: false, IsIndexer: false } property)
                {
                    continue;
                }
                var hidden = properties.FindIndex(p => p.Name == property.Name);
                if (hidden < 0) properties.Add(property);
                else properties[hidden] = property;
            }
        }
        return properties;
    }
}
