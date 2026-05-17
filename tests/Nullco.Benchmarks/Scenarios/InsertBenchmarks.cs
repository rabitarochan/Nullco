using BenchmarkDotNet.Attributes;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Nullco.Benchmarks.Models;

namespace Nullco.Benchmarks.Scenarios;

/// <summary>
/// Scenario 3: single-row INSERT.
///
/// To keep iterations independent we wipe extra rows and re-seed via [IterationSetup].
/// We deliberately reset to the same N-row baseline so memory usage of helpers does not
/// drift across iterations.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class InsertBenchmarks
{
    /// <summary>Id used for the row inserted in each iteration. Must be > seed row count.</summary>
    private const int InsertId = 9001;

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

    [IterationCleanup]
    public void IterationCleanup()
    {
        // Remove the row inserted by this iteration so the next one starts from the same state.
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "DELETE FROM users WHERE id = @id";
        var p = cmd.CreateParameter();
        p.ParameterName = "@id";
        p.Value = InsertId;
        cmd.Parameters.Add(p);
        cmd.ExecuteNonQuery();

        // Detach EF entity in case it stayed tracked from a previous iteration.
        _ef.ChangeTracker.Clear();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _ef.Dispose();
        _connection.Dispose();
    }

    [Benchmark(Baseline = true, Description = "Nullco")]
    public int Nullco_Insert() =>
        _nullco.Insert(new User(InsertId, "carol", "carol@example.com"));

    [Benchmark(Description = "Dapper")]
    public int Dapper_Insert() =>
        _connection.Execute(
            "INSERT INTO users (id, name, email) VALUES (@id, @name, @email)",
            new { id = InsertId, name = "carol", email = "carol@example.com" });

    [Benchmark(Description = "EF Core")]
    public int EfCore_Insert()
    {
        _ef.Users.Add(new EfUser { Id = InsertId, Name = "carol", Email = "carol@example.com" });
        return _ef.SaveChanges();
    }

    [Benchmark(Description = "ADO.NET (hand-rolled)")]
    public int AdoNet_Insert()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "INSERT INTO users (id, name, email) VALUES (@id, @name, @email)";

        var pId = cmd.CreateParameter();
        pId.ParameterName = "@id";
        pId.Value = InsertId;
        cmd.Parameters.Add(pId);

        var pName = cmd.CreateParameter();
        pName.ParameterName = "@name";
        pName.Value = "carol";
        cmd.Parameters.Add(pName);

        var pEmail = cmd.CreateParameter();
        pEmail.ParameterName = "@email";
        pEmail.Value = "carol@example.com";
        cmd.Parameters.Add(pEmail);

        return cmd.ExecuteNonQuery();
    }
}
