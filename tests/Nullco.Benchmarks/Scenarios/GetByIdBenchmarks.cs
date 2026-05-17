using BenchmarkDotNet.Attributes;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Nullco.Benchmarks.Models;

namespace Nullco.Benchmarks.Scenarios;

/// <summary>
/// Scenario 1: single-row lookup by primary key (SELECT ... WHERE id = @id).
///
/// All four implementations are compared on the same SQLite in-memory connection / database.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class GetByIdBenchmarks
{
    private const int LookupId = 42;

    private SqliteConnection _connection = null!;
    private NullcoUserRepository _nullco = null!;
    private BenchmarkDbContext _ef = null!;

    [GlobalSetup]
    public void Setup()
    {
        _connection = BenchmarkDatabase.OpenSeeded();
        _nullco = new NullcoUserRepository(_connection);

        var options = new DbContextOptionsBuilder<BenchmarkDbContext>()
            .UseSqlite(_connection)
            .Options;
        _ef = new BenchmarkDbContext(options);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _ef.Dispose();
        _connection.Dispose();
    }

    [Benchmark(Baseline = true, Description = "Nullco")]
    public User? Nullco_GetById() => _nullco.FindById(LookupId);

    [Benchmark(Description = "Dapper")]
    public User? Dapper_GetById() =>
        _connection.QueryFirstOrDefault<User>(
            "SELECT id, name, email FROM users WHERE id = @id",
            new { id = LookupId });

    [Benchmark(Description = "EF Core (AsNoTracking)")]
    public EfUser? EfCore_GetById() =>
        _ef.Users.AsNoTracking().FirstOrDefault(u => u.Id == LookupId);

    [Benchmark(Description = "ADO.NET (hand-rolled)")]
    public User? AdoNet_GetById()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT id, name, email FROM users WHERE id = @id";
        var p = cmd.CreateParameter();
        p.ParameterName = "@id";
        p.Value = LookupId;
        cmd.Parameters.Add(p);

        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var id = reader.GetInt32(0);
        var name = reader.GetString(1);
        var email = reader.IsDBNull(2) ? null : reader.GetString(2);
        return new User(id, name, email);
    }
}
