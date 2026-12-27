using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Nullco.Aggregates;
using Nullco.Models;

namespace Nullco.Emit;

/// <summary>projection の interface を実装する record を出力する。</summary>
internal sealed class ProjectionImplementationEmitter
{
    private readonly Dictionary<string, string> _names = new(System.StringComparer.Ordinal);
    private readonly List<ProjectionImplementationModel> _implementations = new();

    public bool IsEmpty => _implementations.Count == 0;

    /// <summary>実装する record の名前を返す。 同じ interface には同じ名前を返し、 record は 1 つだけ出力する。</summary>
    public string Register(ProjectionImplementationModel implementation)
    {
        if (_names.TryGetValue(implementation.InterfaceTypeName, out var existing))
        {
            return existing;
        }
        var name = implementation.Name;
        for (var i = 2; _names.ContainsValue(name); i++)
        {
            name = implementation.Name + i.ToString(CultureInfo.InvariantCulture);
        }
        _names.Add(implementation.InterfaceTypeName, name);
        _implementations.Add(implementation with { Name = name });
        return name;
    }

    /// <summary>netstandard2.0 に無い IsExternalInit を使わないよう、 init の無いプロパティを自分で書く。</summary>
    public void Emit(IndentedWriter writer)
    {
        for (var i = 0; i < _implementations.Count; i++)
        {
            if (i > 0)
            {
                writer.WriteLine();
            }
            var implementation = _implementations[i];
            var properties = implementation.Properties.Select(static p => (p.TypeName, Name: AggregateSymbols.Identifier(p.Name))).ToList();
            writer.WriteLine("public sealed record " + implementation.Name + "(" + string.Join(", ", properties.Select(static p => p.TypeName + " " + p.Name)) + ") : " + implementation.InterfaceTypeName);
            using (writer.BeginBlock())
            {
                foreach (var (type, name) in properties)
                {
                    writer.WriteLine("public " + type + " " + name + " { get; } = " + name + ";");
                }
            }
        }
    }
}
