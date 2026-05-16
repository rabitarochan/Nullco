using Nullco.Naming;

namespace Nullco.Models;

internal readonly record struct NullcoBuildOptions(
    string? DefaultDialect,
    string? NamingConvention)
{
    public static NullcoBuildOptions Empty => new(null, null);

    public NamingConventionKind NamingConventionKind
        => Nullco.Naming.NamingConvention.Resolve(NamingConvention);
}
