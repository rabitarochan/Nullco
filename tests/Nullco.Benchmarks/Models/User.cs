namespace Nullco.Benchmarks.Models;

/// <summary>
/// Shared user entity used by Nullco / Dapper / ADO.NET benchmark code paths.
///
/// This is a mutable class (not a record) so that Dapper's default materialiser
/// can construct it via the parameterless constructor + property setters. SQLite
/// returns INTEGER columns as <c>long</c>, which would otherwise mismatch the
/// positional constructor parameters of a record. Keeping the same DTO for all
/// three non-EF libraries keeps the comparison apples-to-apples.
///
/// EF Core has its own entity (<see cref="EfUser"/>) only because we need EF's
/// model builder to bind to column names.
/// </summary>
public sealed class User
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Email { get; set; }

    public User() { }

    public User(int id, string name, string? email)
    {
        Id = id;
        Name = name;
        Email = email;
    }
}
