using Microsoft.CodeAnalysis;

namespace Nullco.Models;

internal readonly record struct DiagnosticInfo(
    DiagnosticDescriptor Descriptor,
    LocationInfo? Location,
    EquatableArray<string> MessageArgs)
{
    public Diagnostic ToDiagnostic()
    {
        var location = Location?.ToLocation() ?? Microsoft.CodeAnalysis.Location.None;
        var args = new object?[MessageArgs.Length];
        for (var i = 0; i < MessageArgs.Length; i++)
        {
            args[i] = MessageArgs[i];
        }
        return Diagnostic.Create(Descriptor, location, args);
    }
}
