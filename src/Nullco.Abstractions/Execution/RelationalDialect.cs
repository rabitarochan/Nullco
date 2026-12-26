using System;
using System.Globalization;
using System.Text;

// generator は Abstractions を実行時に参照できないため、 SQL の方言は source を共有する
#if NULLCO_GENERATOR
namespace Nullco.Aggregates;
#else
namespace Nullco.Abstractions;
#endif

internal enum GeneratedKeyStrategy
{
    /// <summary>INSERT 末尾の <c>RETURNING col</c> を result set として読む。</summary>
    ReturningClause,

    /// <summary>VALUES の前に置く <c>OUTPUT INSERTED.col</c> を result set として読む (SQL Server)。</summary>
    OutputClause,

    /// <summary>INSERT 直後の <c>SELECT LAST_INSERT_ID()</c> (MySQL)。</summary>
    LastInsertId,

    /// <summary><c>RETURNING col INTO :p</c> の出力 parameter (Oracle)。</summary>
    ReturningIntoParameter,
}

internal enum MultiRowInsert
{
    /// <summary><c>INSERT INTO t (…) VALUES (…), (…)</c>。</summary>
    Values,

    /// <summary><c>INSERT ALL INTO t (…) VALUES (…) INTO t (…) VALUES (…) SELECT 1 FROM DUAL</c> (Oracle)。</summary>
    InsertAll,
}

/// <summary>集約操作の SQL を組み立てるための、 DB ごとの差分。 生成コードがコンパイル時に 1 つを選ぶ。</summary>
#if NULLCO_GENERATOR
internal
#else
public
#endif
abstract class RelationalDialect
{
    /// <summary>dialect 未指定時。 識別子を quote せず、 <c>LIMIT/OFFSET</c> と <c>RETURNING</c> を使う。</summary>
    public static RelationalDialect Default { get; } = new DefaultRelationalDialect();

    public static RelationalDialect Sqlite { get; } = new SqliteRelationalDialect();

    public static RelationalDialect PostgreSql { get; } = new PostgreSqlRelationalDialect();

    public static RelationalDialect SqlServer { get; } = new SqlServerRelationalDialect();

    public static RelationalDialect MySql { get; } = new MySqlRelationalDialect();

    public static RelationalDialect Oracle { get; } = new OracleRelationalDialect();

    /// <summary>採番された ID を受け取る出力 parameter の名前 (Oracle)。</summary>
    internal const string GeneratedIdParameter = "generated_id";

    private protected RelationalDialect()
    {
    }

    /// <summary>生成コード用。 独自の命名規則が返す識別子は、 実行時に quote する。</summary>
    public string QuoteIdentifier(string identifier) => Quote(identifier);

    internal abstract string SystemName { get; }

    internal virtual string ParameterPrefix => "@";

    internal virtual GeneratedKeyStrategy KeyStrategy => GeneratedKeyStrategy.ReturningClause;

    internal virtual string InsertDefaultValues => " DEFAULT VALUES";

    /// <summary>複数行の INSERT を 1 文に書く形。</summary>
    internal virtual MultiRowInsert MultiRowInsert => MultiRowInsert.Values;

    internal abstract string Quote(string identifier);

    internal string QuoteTable(string? schema, string table)
        => string.IsNullOrEmpty(schema) ? Quote(table) : Quote(schema!) + "." + Quote(table);

    internal virtual void AppendPaging(StringBuilder sql, int? limit, long offset, bool isSorted)
    {
        if (limit is { } max)
        {
            sql.Append(" LIMIT ").Append(max.ToString(CultureInfo.InvariantCulture));
        }
        if (offset > 0)
        {
            sql.Append(" OFFSET ").Append(offset.ToString(CultureInfo.InvariantCulture));
        }
    }

    /// <summary>FROM 句の table 名の直後に置く lock hint。</summary>
    internal virtual string LockTableHint(LockMode mode) => string.Empty;

    /// <summary>SELECT 文の末尾に置く lock 句。</summary>
    internal virtual string LockSuffix(LockMode mode) => string.Empty;

    /// <summary>件数制限と行 lock を同じ SELECT に書けるか。 書けない場合は、 対象の行を subquery で選んでから lock する。</summary>
    internal virtual bool SupportsLockWithPaging => true;

    internal virtual string NextSequenceValue(string quotedSequence)
        => throw new NotSupportedException($"Sequences are not supported on '{SystemName}'.");

    /// <summary>LIKE パターン内のワイルドカードを <c>!</c> で escape する。</summary>
    internal virtual string EscapeLike(string value)
        => value.Replace("!", "!!").Replace("%", "!%").Replace("_", "!_");

    /// <summary>ID を明示した INSERT を包む (SQL Server の IDENTITY_INSERT 用)。</summary>
    internal virtual string WrapInsertWithExplicitId(string insertSql, string quotedTable) => insertSql;

    private protected static void AppendOffsetFetch(StringBuilder sql, int? limit, long offset)
    {
        sql.Append(" OFFSET ").Append(offset.ToString(CultureInfo.InvariantCulture)).Append(" ROWS");
        if (limit is { } max)
        {
            sql.Append(" FETCH NEXT ").Append(max.ToString(CultureInfo.InvariantCulture)).Append(" ROWS ONLY");
        }
    }

    private protected static string QuoteWith(string identifier, char open, char close)
        => open + identifier.Replace(close.ToString(), new string(close, 2)) + close;

    private sealed class DefaultRelationalDialect : RelationalDialect
    {
        internal override string SystemName => "other";

        internal override string Quote(string identifier) => identifier;
    }

    private sealed class SqliteRelationalDialect : RelationalDialect
    {
        internal override string SystemName => "sqlite";

        internal override string Quote(string identifier) => QuoteWith(identifier, '"', '"');

        internal override void AppendPaging(StringBuilder sql, int? limit, long offset, bool isSorted)
        {
            // SQLite は LIMIT なしの OFFSET を受け付けない
            if (limit is null && offset > 0)
            {
                sql.Append(" LIMIT -1");
            }
            base.AppendPaging(sql, limit, offset, isSorted);
        }
    }

    private sealed class PostgreSqlRelationalDialect : RelationalDialect
    {
        internal override string SystemName => "postgresql";

        internal override string ParameterPrefix => ":";

        internal override string Quote(string identifier) => QuoteWith(identifier, '"', '"');

        internal override string LockSuffix(LockMode mode) => mode switch
        {
            LockMode.PessimisticRead => " FOR SHARE",
            LockMode.PessimisticWrite => " FOR UPDATE",
            _ => string.Empty,
        };

        internal override string NextSequenceValue(string quotedSequence)
            => "SELECT nextval('" + quotedSequence.Replace("'", "''") + "')";
    }

    private sealed class MySqlRelationalDialect : RelationalDialect
    {
        internal override string SystemName => "mysql";

        internal override GeneratedKeyStrategy KeyStrategy => GeneratedKeyStrategy.LastInsertId;

        internal override string InsertDefaultValues => " () VALUES ()";

        internal override string Quote(string identifier) => QuoteWith(identifier, '`', '`');

        internal override void AppendPaging(StringBuilder sql, int? limit, long offset, bool isSorted)
        {
            // MySQL は LIMIT なしの OFFSET を受け付けない
            if (limit is null && offset > 0)
            {
                sql.Append(" LIMIT 18446744073709551615");
            }
            base.AppendPaging(sql, limit, offset, isSorted);
        }

        internal override string LockSuffix(LockMode mode) => mode switch
        {
            // FOR SHARE は MySQL 8.0 以降のみ。 旧構文は MariaDB を含む全 version で通る
            LockMode.PessimisticRead => " LOCK IN SHARE MODE",
            LockMode.PessimisticWrite => " FOR UPDATE",
            _ => string.Empty,
        };
    }

    private sealed class SqlServerRelationalDialect : RelationalDialect
    {
        internal override string SystemName => "mssql";

        internal override GeneratedKeyStrategy KeyStrategy => GeneratedKeyStrategy.OutputClause;

        internal override string Quote(string identifier) => QuoteWith(identifier, '[', ']');

        internal override void AppendPaging(StringBuilder sql, int? limit, long offset, bool isSorted)
        {
            if (limit is null && offset == 0)
            {
                return;
            }
            if (!isSorted)
            {
                // OFFSET / FETCH は ORDER BY 必須
                sql.Append(" ORDER BY (SELECT NULL)");
            }
            AppendOffsetFetch(sql, limit, offset);
        }

        internal override string LockTableHint(LockMode mode) => mode switch
        {
            LockMode.PessimisticRead => " WITH (HOLDLOCK, ROWLOCK)",
            LockMode.PessimisticWrite => " WITH (UPDLOCK, ROWLOCK)",
            _ => string.Empty,
        };

        internal override string NextSequenceValue(string quotedSequence) => "SELECT NEXT VALUE FOR " + quotedSequence;

        internal override string EscapeLike(string value) => base.EscapeLike(value).Replace("[", "![");

        internal override string WrapInsertWithExplicitId(string insertSql, string quotedTable)
        {
            // IDENTITY 列でなければ何もしない。 集約の更新は子行を同じ ID で入れ直すため必要になる
            var condition = "IF OBJECTPROPERTY(OBJECT_ID(N'" + quotedTable.Replace("'", "''") + "'), 'TableHasIdentity') = 1 ";
            return condition + "SET IDENTITY_INSERT " + quotedTable + " ON;\n"
                + insertSql + ";\n"
                + condition + "SET IDENTITY_INSERT " + quotedTable + " OFF;";
        }
    }

    private sealed class OracleRelationalDialect : RelationalDialect
    {
        internal override string SystemName => "oracle";

        internal override string ParameterPrefix => ":";

        internal override GeneratedKeyStrategy KeyStrategy => GeneratedKeyStrategy.ReturningIntoParameter;

        // 23ai より前は VALUES に複数行を書けない
        internal override MultiRowInsert MultiRowInsert => MultiRowInsert.InsertAll;

        internal override string Quote(string identifier) => QuoteWith(identifier, '"', '"');

        internal override void AppendPaging(StringBuilder sql, int? limit, long offset, bool isSorted)
        {
            if (limit is not null || offset > 0)
            {
                AppendOffsetFetch(sql, limit, offset);
            }
        }

        // Oracle に行単位の共有ロックは無いため、 どちらも FOR UPDATE にする
        internal override string LockSuffix(LockMode mode) => mode == LockMode.None ? string.Empty : " FOR UPDATE";

        internal override bool SupportsLockWithPaging => false;

        internal override string NextSequenceValue(string quotedSequence) => "SELECT " + quotedSequence + ".NEXTVAL FROM DUAL";
    }
}
