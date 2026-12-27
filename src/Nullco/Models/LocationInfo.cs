using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Nullco.Models;

internal readonly record struct LocationInfo(string FilePath, TextSpan TextSpan, LinePositionSpan LineSpan)
{
    public Location ToLocation() => Location.Create(FilePath, TextSpan, LineSpan);

    /// <summary>
    /// compilation の構文木に結び付いた Location を返す。 #pragma warning と .editorconfig は、
    /// 構文木を持つ Location にしか効かない。 対応する構文木が無ければファイル名と位置だけの Location を返す。
    /// </summary>
    public Location ToLocation(Compilation compilation)
    {
        foreach (var tree in compilation.SyntaxTrees)
        {
            if (tree.FilePath == FilePath && TextSpan.End <= tree.Length && tree.GetLineSpan(TextSpan).Span == LineSpan)
            {
                return Location.Create(tree, TextSpan);
            }
        }
        return ToLocation();
    }

    public static LocationInfo? CreateFrom(Location location)
    {
        if (location.SourceTree is null)
        {
            return null;
        }
        return new LocationInfo(
            location.SourceTree.FilePath,
            location.SourceSpan,
            location.GetLineSpan().Span);
    }

    public static LocationInfo? CreateFrom(SyntaxNode node) => CreateFrom(node.GetLocation());
}
