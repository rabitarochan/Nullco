using Microsoft.Data.Sqlite;

namespace Nullco.Benchmarks;

/// <summary>
/// Helpers for opening an in-memory SQLite database seeded with N rows.
/// SQLite ":memory:" databases are bound to a single connection — therefore we keep the
/// connection open for the lifetime of each benchmark iteration via [GlobalSetup].
/// </summary>
internal static class BenchmarkDatabase
{
    /// <summary>Number of rows seeded for ListAll / ParameterizedSelect scenarios.</summary>
    public const int SeedRowCount = 100;

    /// <summary>Connection string used by every benchmark. Each call returns a brand-new in-memory DB.</summary>
    public const string ConnectionString = "Data Source=:memory:";

    public static SqliteConnection OpenSeeded()
    {
        var conn = new SqliteConnection(ConnectionString);
        conn.Open();

        using (var ddl = conn.CreateCommand())
        {
            ddl.CommandText = "CREATE TABLE users (id INTEGER PRIMARY KEY, name TEXT NOT NULL, email TEXT NULL);";
            ddl.ExecuteNonQuery();
        }

        using (var tx = conn.BeginTransaction())
        using (var seed = conn.CreateCommand())
        {
            seed.Transaction = tx;
            seed.CommandText = "INSERT INTO users (id, name, email) VALUES (@id, @name, @email);";
            var pId = seed.CreateParameter();
            pId.ParameterName = "@id";
            seed.Parameters.Add(pId);
            var pName = seed.CreateParameter();
            pName.ParameterName = "@name";
            seed.Parameters.Add(pName);
            var pEmail = seed.CreateParameter();
            pEmail.ParameterName = "@email";
            seed.Parameters.Add(pEmail);

            for (var i = 1; i <= SeedRowCount; i++)
            {
                pId.Value = i;
                pName.Value = "user-" + i;
                pEmail.Value = i % 3 == 0 ? (object)DBNull.Value : "user" + i + "@example.com";
                seed.ExecuteNonQuery();
            }

            tx.Commit();
        }

        return conn;
    }
}
