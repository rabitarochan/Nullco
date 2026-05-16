using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Nullco.Models;

namespace Nullco.Tests.Models;

public class LocationInfoTests
{
    [Fact]
    public void Two_LocationInfos_with_same_components_are_equal()
    {
        var span = new TextSpan(10, 5);
        var lineSpan = new LinePositionSpan(new LinePosition(1, 0), new LinePosition(1, 5));

        var a = new LocationInfo("/path/Foo.cs", span, lineSpan);
        var b = new LocationInfo("/path/Foo.cs", span, lineSpan);

        Assert.Equal(a, b);
    }

    [Fact]
    public void CreateFrom_Location_carries_FilePath_and_Span()
    {
        var tree = CSharpSyntaxTree.ParseText("class C { }", path: "/path/Foo.cs");
        var classNode = tree.GetRoot().DescendantNodes().First();

        var info = LocationInfo.CreateFrom(classNode.GetLocation());

        Assert.NotNull(info);
        Assert.Equal("/path/Foo.cs", info!.Value.FilePath);
        Assert.Equal(classNode.Span, info.Value.TextSpan);
    }

    [Fact]
    public void CreateFrom_returns_null_when_Location_has_no_SourceTree()
    {
        var info = LocationInfo.CreateFrom(Location.None);

        Assert.Null(info);
    }

    [Fact]
    public void ToLocation_roundtrips_FilePath_and_Span()
    {
        var span = new TextSpan(10, 5);
        var lineSpan = new LinePositionSpan(new LinePosition(1, 0), new LinePosition(1, 5));
        var info = new LocationInfo("/path/Foo.cs", span, lineSpan);

        var location = info.ToLocation();

        Assert.Equal("/path/Foo.cs", location.GetLineSpan().Path);
        Assert.Equal(span, location.SourceSpan);
    }
}
