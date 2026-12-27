using Microsoft.CodeAnalysis;

namespace Nullco.Models;

internal readonly record struct DiagnosticInfo(
    DiagnosticDescriptor Descriptor,
    LocationInfo? Location,
    EquatableArray<string> MessageArgs)
{
    public Diagnostic ToDiagnostic() => ToDiagnostic(Location?.ToLocation());

    public Diagnostic ToDiagnostic(Compilation compilation) => ToDiagnostic(Location?.ToLocation(compilation));

    private Diagnostic ToDiagnostic(Location? location)
    {
        var args = new object?[MessageArgs.Length];
        for (var i = 0; i < MessageArgs.Length; i++)
        {
            args[i] = MessageArgs[i];
        }
        return Diagnostic.Create(Descriptor, location ?? Microsoft.CodeAnalysis.Location.None, args);
    }
}
