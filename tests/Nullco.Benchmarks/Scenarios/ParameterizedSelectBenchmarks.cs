using System.Globalization;
using System.Text;
using BenchmarkDotNet.Attributes;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Nullco.Benchmarks.Models;

namespace Nullco.Benchmarks.Scenarios;

/// <summary>
/// Scenario 4: WHERE id IN (...) lookup expanding a 10-element id list.
///
/// Nullco / Dapper expand the @ids parameter automatically. EF Core uses Contains().
/// ADO.NET requires manual placeholder generation — this asymmetry is intentional and
/// representative of real-world usage.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class ParameterizedSelectBenchmarks
{
    private static readonly int[] Ids = new[] { 1, 5, 10, 20, 30, 40, 55, 70, 85, 95 };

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
    public List<User> Nullco_InList() => _nullco.FindByIds(Ids);

    [Benchmark(Description = "Dapper")]
    public List<User> Dapper_InList() =>
        _connection.Query<User>(
            "SELECT id, name, email FROM users WHERE id IN @ids ORDER BY id",
            new { ids = Ids }).AsList();

    [Benchmark(Description = "EF Core (AsNoTracking)")]
    public List<EfUser> EfCore_InList() =>
        _ef.Users.AsNoTracking().Where(u => Ids.Contains(u.Id)).OrderBy(u => u.Id).ToList();

    [Benchmark(Description = "ADO.NET (hand-rolled)")]
    public List<User> AdoNet_InList()
    {
        using var cmd = _connection.CreateCommand();
        var sb = new StringBuilder("SELECT id, name, email FROM users WHERE id IN (");
        for (var i = 0; i < Ids.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(',');
            }
            var name = "@p" + i.ToString(CultureInfo.InvariantCulture);
            sb.Append(name);
            var p = cmd.CreateParameter();
            p.ParameterName = name;
            p.Value = Ids[i];
            cmd.Parameters.Add(p);
        }
        sb.Append(") ORDER BY id");
        cmd.CommandText = sb.ToString();

        using var reader = cmd.ExecuteReader();
        var list = new List<User>(Ids.Length);
        while (reader.Read())
        {
            var id = reader.GetInt32(0);
            var nameCol = reader.GetString(1);
            var email = reader.IsDBNull(2) ? null : reader.GetString(2);
            list.Add(new User(id, nameCol, email));
        }
        return list;
    }
}
