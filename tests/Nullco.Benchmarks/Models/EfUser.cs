namespace Nullco.Benchmarks.Models;

/// <summary>
/// EF Core requires a class entity (not a record) with a parameterless constructor for change-tracking.
/// </summary>
public sealed class EfUser
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Email { get; set; }
}
