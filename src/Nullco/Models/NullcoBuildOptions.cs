namespace Nullco.Models;

internal readonly record struct NullcoBuildOptions(
    string? DefaultDialect,
    string? NamingConvention)
{
    public static NullcoBuildOptions Empty => new(null, null);
}
