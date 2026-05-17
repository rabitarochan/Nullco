using BenchmarkDotNet.Attributes;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Nullco.Benchmarks.Models;

namespace Nullco.Benchmarks.Scenarios;

/// <summary>
/// Scenario 2: SELECT all rows (~100 rows). Stresses materialisation overhead.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class ListAllBenchmarks
{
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
    public List<User> Nullco_ListAll() => _nullco.ListAll();

    [Benchmark(Description = "Dapper")]
    public List<User> Dapper_ListAll() =>
        _connection.Query<User>("SELECT id, name, email FROM users ORDER BY id").AsList();

    [Benchmark(Description = "EF Core (AsNoTracking)")]
    public List<EfUser> EfCore_ListAll() =>
        _ef.Users.AsNoTracking().OrderBy(u => u.Id).ToList();

    [Benchmark(Description = "ADO.NET (hand-rolled)")]
    public List<User> AdoNet_ListAll()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT id, name, email FROM users ORDER BY id";

        using var reader = cmd.ExecuteReader();
        var list = new List<User>(BenchmarkDatabase.SeedRowCount);
        while (reader.Read())
        {
            var id = reader.GetInt32(0);
            var name = reader.GetString(1);
            var email = reader.IsDBNull(2) ? null : reader.GetString(2);
            list.Add(new User(id, name, email));
        }
        return list;
    }
}
