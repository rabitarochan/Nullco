using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Nullco.Models;

namespace Nullco.Tests.Models;

public class DiagnosticInfoTests
{
#pragma warning disable RS2008 // sample descriptor for tests; the real catalogue is added in E-9 with release tracking
    private static readonly DiagnosticDescriptor SampleDescriptor = new(
        id: "NULL999",
        title: "Sample",
        messageFormat: "Method '{0}' is broken",
        category: "Nullco",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);
#pragma warning restore RS2008

    private static LocationInfo SampleLocation =>
        new("/path/Foo.cs", new TextSpan(0, 10), new LinePositionSpan(new LinePosition(0, 0), new LinePosition(0, 10)));

    [Fact]
    public void Same_components_produce_equal_DiagnosticInfos()
    {
        var a = new DiagnosticInfo(SampleDescriptor, SampleLocation, new EquatableArray<string>(new[] { "Foo" }));
        var b = new DiagnosticInfo(SampleDescriptor, SampleLocation, new EquatableArray<string>(new[] { "Foo" }));

        Assert.Equal(a, b);
    }

    [Fact]
    public void Different_message_args_make_DiagnosticInfos_not_equal()
    {
        var a = new DiagnosticInfo(SampleDescriptor, SampleLocation, new EquatableArray<string>(new[] { "Foo" }));
        var b = new DiagnosticInfo(SampleDescriptor, SampleLocation, new EquatableArray<string>(new[] { "Bar" }));

        Assert.NotEqual(a, b);
    }

    [Fact]
    public void ToDiagnostic_carries_id_severity_and_formatted_message()
    {
        var info = new DiagnosticInfo(SampleDescriptor, SampleLocation, new EquatableArray<string>(new[] { "Get" }));

        var diagnostic = info.ToDiagnostic();

        Assert.Equal("NULL999", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("Method 'Get' is broken", diagnostic.GetMessage());
    }

    [Fact]
    public void ToDiagnostic_uses_Location_None_when_LocationInfo_is_null()
    {
        var info = new DiagnosticInfo(SampleDescriptor, Location: null, MessageArgs: EquatableArray<string>.Empty);

        var diagnostic = info.ToDiagnostic();

        Assert.Equal(Location.None, diagnostic.Location);
    }
}
