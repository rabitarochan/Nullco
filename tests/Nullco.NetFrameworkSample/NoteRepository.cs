using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Nullco.Abstractions;

namespace Nullco.NetFrameworkSample;

[NullcoTable("notes")]
public sealed class Note
{
    [NullcoId]
    public long Id { get; set; }
    public string Title { get; set; } = "";
}

/// <summary>非同期の戻り値の形を、 生成コードの種類ごとに 1 つずつ並べる。</summary>
public partial class NoteRepository
{
    private readonly DbConnection _connection;

    [NullcoLogger]
    private readonly ILogger _logger;

    public NoteRepository(DbConnection connection, ILogger logger)
    {
        _connection = connection;
        _logger = logger;
    }

    [NullcoQuery("INSERT INTO notes (id, title) VALUES (@id, @title)")]
    public partial Task InsertAsync(long id, string title, CancellationToken ct = default);

    [NullcoQuery("DELETE FROM notes WHERE id = @id")]
    public partial Task<int> DeleteAsync(long id, CancellationToken ct = default);

    [NullcoQuery("SELECT COUNT(*) FROM notes")]
    public partial Task<long> CountAsync(CancellationToken ct = default);

    [NullcoQuery("SELECT id, title FROM notes WHERE id = @id")]
    public partial Task<Note?> FindAsync(long id, CancellationToken ct = default);

    [NullcoQuery("SELECT id, title FROM notes WHERE id IN (@ids) ORDER BY id")]
    public partial Task<List<Note>> FindAllAsync(IReadOnlyList<long> ids, CancellationToken ct = default);

    [NullcoQuery("SELECT id, title FROM notes ORDER BY id")]
    public partial Task<Page<Note>> FindPageAsync(int pageSize, int pageIndex, CancellationToken ct = default);

    [NullcoQuery("SELECT id, title FROM notes ORDER BY id")]
    public partial IAsyncEnumerable<Note> StreamAsync(CancellationToken ct = default);

    [NullcoStoredProcedure("note_summary")]
    public partial Task<(IReadOnlyList<Note>, IReadOnlyList<Note>)> SummaryAsync(CancellationToken ct = default);
}

/// <summary>呼び出しごとに接続を作る repository。 接続の破棄も生成コードが行う。</summary>
public partial class NoteFactoryRepository
{
    [NullcoConnection]
    private readonly Func<DbConnection> _factory;

    public NoteFactoryRepository(Func<DbConnection> factory)
    {
        _factory = factory;
    }

    [NullcoQuery("SELECT id, title FROM notes ORDER BY id")]
    public partial Task<List<Note>> FindAllAsync(CancellationToken ct = default);
}

/// <summary>集約の repository と、 集約を返す手書きの SQL。</summary>
public partial class NoteAggregateRepository : IAsyncCrudRepository<Note, long>
{
    private readonly DbConnection _connection;

    public NoteAggregateRepository(DbConnection connection)
    {
        _connection = connection;
    }

    [NullcoQuery("SELECT id, title FROM notes WHERE title = @title")]
    public partial Task<List<Note>> FindTitledAsync(string title, CancellationToken ct = default);
}
