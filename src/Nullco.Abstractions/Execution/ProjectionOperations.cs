using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading.Tasks;

namespace Nullco.Abstractions;

/// <summary>集約の一部の列だけを DTO に読む mapping。 <paramref name="paths"/> の順に列を SELECT する。</summary>
public sealed class ProjectionMapping<TDto>(string[] paths, Func<DbDataReader, TDto> read)
{
    internal string[] Paths { get; } = paths;

    internal Func<DbDataReader, TDto> Read { get; } = read;
}

/// <summary>集約の query を実行し、 結果を DTO で返す。 関連は読み込まない。</summary>
public sealed class ProjectionOperations<T, TDto> : QueryOperations<TDto>
    where T : class
{
    private readonly EntityMapping<T> _mapping;
    private readonly ProjectionMapping<TDto> _projection;
    private readonly RootSql _rootSql;
    private readonly string _selectList;

    internal ProjectionOperations(OperationSettings settings, RelationalDialect dialect, EntityMapping<T> mapping, RootSql rootSql, ProjectionMapping<TDto> projection)
        : base(settings, dialect)
    {
        _mapping = mapping;
        _rootSql = rootSql;
        _projection = projection;
        _selectList = string.Join(", ", projection.Paths.Select(p => dialect.Quote(mapping.Resolve(p).Name)));
    }

    private protected override Func<DbDataReader, Func<DbDataReader, TDto>>? RowReader => _ => _projection.Read;

    private protected override SqlText BuildQuery(DbSession session, AggregateQuery query)
    {
        var sql = session.Sql();
        if (query.Distinct)
        {
            QueryRenderer.CheckDistinct(_projection.Paths, query);
        }
        if (query.Statement is not null)
        {
            QueryRenderer.AppendStatement(sql, _mapping, query);
        }
        else if (query.Distinct)
        {
            QueryRenderer.AppendDistinctSelect(sql, _mapping, _rootSql, _selectList, query);
        }
        else
        {
            QueryRenderer.AppendSelect(sql, _mapping, _rootSql, "SELECT " + _selectList + " FROM " + _rootSql.Table, query);
        }
        return sql;
    }

    private protected override async ValueTask<List<TDto>> LoadAsync(DbSession session, AggregateQuery query)
    {
        var items = new List<TDto>();
        await session.QueryAsync(BuildQuery(session, query), reader => items.Add(_projection.Read(reader))).ConfigureAwait(false);
        return items;
    }

    private protected override ValueTask<long> CountAsync(DbSession session, AggregateQuery query)
    {
        var sql = session.Sql();
        if (query.Distinct && query.Statement is null)
        {
            sql.Append("SELECT COUNT(*) FROM ");
            QueryRenderer.AppendDistinctRows(sql, _mapping, _rootSql, _selectList, query.Criteria);
        }
        else
        {
            QueryRenderer.AppendCount(sql, _mapping, _rootSql, query);
        }
        return session.CountAsync(sql);
    }
}
