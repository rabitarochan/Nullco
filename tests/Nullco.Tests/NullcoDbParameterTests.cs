// v3.4 hotfix: NullcoDbParameter.SafeAdd 単体テスト。
// provider 固有の DbParameter (SqlParameter / NpgsqlParameter 等) は内部に Parent (owning
// DbParameterCollection) 参照を持ち、 同じ instance を複数 DbCommand に Add しようとすると
// 「既に別 collection に属する」例外を投げる ADO.NET の不可思議仕様がある。
// SafeAdd は reflection で Parent property を read → 該当 collection から Remove → 新 command に Add を行う。
//
// 本テストでは provider に依存しない fake DbParameter を用意し、 SafeAdd の挙動 (detach + add、
// 同一 command への再 Add は no-op skip、 null guard) を pin する。

using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using Nullco.Abstractions;

namespace Nullco.Tests;

public class NullcoDbParameterTests
{
    private static IEnumerable<DbParameter> AsSequence(DbParameterCollection coll)
        => coll.Cast<DbParameter>();

    // ----- 1. happy path: 別 collection から detach して新 command に Add できる -----

    [Fact]
    public void SafeAdd_detaches_parameter_from_previous_collection_and_adds_to_new_command()
    {
        var prev = new FakeDbCommand();
        var next = new FakeDbCommand();
        var param = new FakeDbParameterWithParent { ParameterName = "@x" };

        // 1 回目: prev に Add (Parent が prev.Parameters になる)
        prev.Parameters.Add(param);
        Assert.Same(prev.Parameters, param.Parent);
        Assert.Contains(param, AsSequence(prev.Parameters));

        // 2 回目: SafeAdd で next に Add (prev から detach されて next に attach)
        NullcoDbParameter.SafeAdd(next, param);

        Assert.Same(next.Parameters, param.Parent);
        Assert.Contains(param, AsSequence(next.Parameters));
        Assert.DoesNotContain(param, AsSequence(prev.Parameters));
    }

    // ----- 2. 初回 Add: Parent が null の parameter は何もせずに Add -----

    [Fact]
    public void SafeAdd_with_no_previous_parent_simply_adds_to_command()
    {
        var cmd = new FakeDbCommand();
        var param = new FakeDbParameterWithParent { ParameterName = "@x" };

        Assert.Null(param.Parent);

        NullcoDbParameter.SafeAdd(cmd, param);

        Assert.Same(cmd.Parameters, param.Parent);
        Assert.Contains(param, AsSequence(cmd.Parameters));
    }

    // ----- 3. ReferenceEquals: 同じ command に再 Add しても Remove → Add の往復をしない -----

    [Fact]
    public void SafeAdd_same_command_does_not_remove_then_readd()
    {
        var cmd = new FakeDbCommand();
        var param = new FakeDbParameterWithParent { ParameterName = "@x" };
        cmd.Parameters.Add(param);
        var initialCount = cmd.Parameters.Count;

        // 同じ command に再度 SafeAdd: 既に attach 済 → Remove はせず Add のみ
        // (DbParameterCollection.Add は通常重複追加を許容するため Count は増えうるが、
        //  少なくとも Remove → Add の往復を避けることで Parent ref が壊れないことを担保する)
        NullcoDbParameter.SafeAdd(cmd, param);

        // 同一 collection 判定で Remove は skip される (FakeDbParameterCollection の RemoveCount で検証)
        Assert.Equal(0, ((FakeDbParameterCollection)cmd.Parameters).RemoveCalls);
        // Parent は cmd のまま
        Assert.Same(cmd.Parameters, param.Parent);
    }

    // ----- 4. null guard -----

    [Fact]
    public void SafeAdd_null_command_throws_ArgumentNullException()
    {
        var param = new FakeDbParameterWithParent { ParameterName = "@x" };
        Assert.Throws<ArgumentNullException>(() => NullcoDbParameter.SafeAdd(null!, param));
    }

    [Fact]
    public void SafeAdd_null_parameter_throws_ArgumentNullException()
    {
        var cmd = new FakeDbCommand();
        Assert.Throws<ArgumentNullException>(() => NullcoDbParameter.SafeAdd(cmd, null!));
    }

    // ----- 5. Parent property が無い / 値を返せない DbParameter でも例外を出さず Add する -----

    [Fact]
    public void SafeAdd_parameter_without_Parent_property_still_adds()
    {
        var cmd = new FakeDbCommand();
        // FakeDbParameterNoParent は Parent property / _parent field を持たない最小 DbParameter
        var param = new FakeDbParameterNoParent { ParameterName = "@x" };

        NullcoDbParameter.SafeAdd(cmd, param);

        Assert.Contains(param, AsSequence(cmd.Parameters));
    }

    // ----- 6. _parent field 経由 (Microsoft.Data.SqlClient.SqlParameter 形式) でも detach できる -----

    [Fact]
    public void SafeAdd_detaches_via_private_underscore_parent_field()
    {
        // Microsoft.Data.SqlClient.SqlParameter は property "Parent" ではなく
        // private field "_parent" に owning collection の参照を持つ。
        // 本テストは field 経由 detach が動作することを pin する。
        var prev = new FakeDbCommand();
        var next = new FakeDbCommand();
        var param = new FakeDbParameterWithUnderscoreParent { ParameterName = "@x" };

        prev.Parameters.Add(param);
        Assert.Same(prev.Parameters, param.GetUnderscoreParent());

        NullcoDbParameter.SafeAdd(next, param);

        Assert.Same(next.Parameters, param.GetUnderscoreParent());
        Assert.Contains(param, AsSequence(next.Parameters));
        Assert.DoesNotContain(param, AsSequence(prev.Parameters));
    }

    // ----- 7. m_collRef field 経由 (Oracle.ManagedDataAccess.Client.OracleParameter 形式) -----

    [Fact]
    public void SafeAdd_detaches_via_private_m_collRef_field_oracle()
    {
        // Oracle.ManagedDataAccess.Client.OracleParameter は private field "m_collRef" に
        // owning collection (OracleParameterCollection) の参照を持つ。 v3.4 hotfix で
        // BuildParentAccessor の候補に "m_collRef" を追加した。 本テストはその field 経由 detach
        // が動作することを pin する (Oracle integration test の SP OUT 引数 ORA-50030 回避)。
        var prev = new FakeDbCommand();
        var next = new FakeDbCommand();
        var param = new FakeDbParameterWithMCollRef { ParameterName = ":x" };

        prev.Parameters.Add(param);
        Assert.Same(prev.Parameters, param.GetMCollRef());

        NullcoDbParameter.SafeAdd(next, param);

        Assert.Same(next.Parameters, param.GetMCollRef());
        Assert.Contains(param, AsSequence(next.Parameters));
        Assert.DoesNotContain(param, AsSequence(prev.Parameters));
    }

    // ----- fakes (provider 非依存) -----

#pragma warning disable CS8765 // override の nullable 注釈は test fake では緩和して構わない
    /// <summary>
    /// Parent (internal property) を持つ FakeDbParameter。 provider 固有 DbParameter の挙動を模す。
    /// </summary>
    private sealed class FakeDbParameterWithParent : DbParameter
    {
        public override DbType DbType { get; set; }
        public override ParameterDirection Direction { get; set; }
        public override bool IsNullable { get; set; }
        public override string ParameterName { get; set; } = string.Empty;
        public override string SourceColumn { get; set; } = string.Empty;
        public override object? Value { get; set; }
        public override bool SourceColumnNullMapping { get; set; }
        public override int Size { get; set; }
        public override void ResetDbType() { }

        // SafeAdd が reflection で読む property。 internal (NonPublic) でも探索できることを担保。
        internal DbParameterCollection? Parent { get; set; }
    }

    /// <summary>
    /// Microsoft.Data.SqlClient.SqlParameter と同じく "_parent" という private field 経由で
    /// owning collection を track する FakeDbParameter。 property "Parent" は持たない。
    /// </summary>
    private sealed class FakeDbParameterWithUnderscoreParent : DbParameter
    {
        public override DbType DbType { get; set; }
        public override ParameterDirection Direction { get; set; }
        public override bool IsNullable { get; set; }
        public override string ParameterName { get; set; } = string.Empty;
        public override string SourceColumn { get; set; } = string.Empty;
        public override object? Value { get; set; }
        public override bool SourceColumnNullMapping { get; set; }
        public override int Size { get; set; }
        public override void ResetDbType() { }

        // SafeAdd が reflection で見つけるべき field。 名前は SqlParameter 同様 "_parent"。
        // type は object (declared) だが actual は DbParameterCollection。
#pragma warning disable CS0649, IDE0044, IDE0051
        private object? _parent;
#pragma warning restore CS0649, IDE0044, IDE0051

        public DbParameterCollection? GetUnderscoreParent() => _parent as DbParameterCollection;
        public void SetUnderscoreParent(DbParameterCollection? c) => _parent = c;
    }

    /// <summary>
    /// Oracle.ManagedDataAccess.Client.OracleParameter と同じく "m_collRef" という private field 経由で
    /// owning collection を track する FakeDbParameter。 property "Parent" は持たない。
    /// </summary>
    private sealed class FakeDbParameterWithMCollRef : DbParameter
    {
        public override DbType DbType { get; set; }
        public override ParameterDirection Direction { get; set; }
        public override bool IsNullable { get; set; }
        public override string ParameterName { get; set; } = string.Empty;
        public override string SourceColumn { get; set; } = string.Empty;
        public override object? Value { get; set; }
        public override bool SourceColumnNullMapping { get; set; }
        public override int Size { get; set; }
        public override void ResetDbType() { }

        // SafeAdd が reflection で見つけるべき field。 名前は OracleParameter 同様 "m_collRef"。
#pragma warning disable CS0649, IDE0044, IDE0051
        private object? m_collRef;
#pragma warning restore CS0649, IDE0044, IDE0051

        public DbParameterCollection? GetMCollRef() => m_collRef as DbParameterCollection;
        public void SetMCollRef(DbParameterCollection? c) => m_collRef = c;
    }

    /// <summary>Parent property / _parent field を持たない FakeDbParameter (reflection が null を返すケース)。</summary>
    private sealed class FakeDbParameterNoParent : DbParameter
    {
        public override DbType DbType { get; set; }
        public override ParameterDirection Direction { get; set; }
        public override bool IsNullable { get; set; }
        public override string ParameterName { get; set; } = string.Empty;
        public override string SourceColumn { get; set; } = string.Empty;
        public override object? Value { get; set; }
        public override bool SourceColumnNullMapping { get; set; }
        public override int Size { get; set; }
        public override void ResetDbType() { }
    }
#pragma warning restore CS8765

#pragma warning disable CS8765 // override の nullable 注釈は test fake では緩和して構わない
    private sealed class FakeDbCommand : DbCommand
    {
        private readonly FakeDbParameterCollection _parameters = new();
        public override string CommandText { get; set; } = string.Empty;
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get; set; }
        protected override DbParameterCollection DbParameterCollection => _parameters;
        protected override DbTransaction? DbTransaction { get; set; }
        public override void Cancel() { }
        public override int ExecuteNonQuery() => 0;
        public override object? ExecuteScalar() => null;
        public override void Prepare() { }
        protected override DbParameter CreateDbParameter() => new FakeDbParameterWithParent();
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
            => throw new NotSupportedException();
    }
#pragma warning restore CS8765

    /// <summary>
    /// Parent を自前で book-keep する FakeDbParameterCollection。
    /// Add 時に FakeDbParameterWithParent.Parent を this に設定し、 Remove 時に null に戻す。
    /// 実 provider の SqlParameter / NpgsqlParameter の挙動を模す。
    /// </summary>
    private sealed class FakeDbParameterCollection : DbParameterCollection
    {
        private readonly List<DbParameter> _list = new();

        /// <summary>Remove 呼び出し回数 (テスト assertion 用)。</summary>
        public int RemoveCalls { get; private set; }

        public override int Count => _list.Count;
        public override object SyncRoot { get; } = new object();

        public override int Add(object value)
        {
            var p = (DbParameter)value;
            _list.Add(p);
            AttachParent(p);
            return _list.Count - 1;
        }

        private void AttachParent(DbParameter p)
        {
            if (p is FakeDbParameterWithParent fp) fp.Parent = this;
            else if (p is FakeDbParameterWithUnderscoreParent fu) fu.SetUnderscoreParent(this);
            else if (p is FakeDbParameterWithMCollRef fm) fm.SetMCollRef(this);
        }

        private void DetachParent(DbParameter p)
        {
            if (p is FakeDbParameterWithParent fp && ReferenceEquals(fp.Parent, this)) fp.Parent = null;
            else if (p is FakeDbParameterWithUnderscoreParent fu && ReferenceEquals(fu.GetUnderscoreParent(), this))
                fu.SetUnderscoreParent(null);
            else if (p is FakeDbParameterWithMCollRef fm && ReferenceEquals(fm.GetMCollRef(), this))
                fm.SetMCollRef(null);
        }

        public override void AddRange(Array values)
        {
            foreach (var v in values) Add(v!);
        }

        public override void Clear()
        {
            foreach (var p in _list)
            {
                DetachParent(p);
            }
            _list.Clear();
        }

        public override bool Contains(object value) => _list.Contains((DbParameter)value);
        public override bool Contains(string value) => IndexOf(value) >= 0;
        public override void CopyTo(Array array, int index) => ((ICollection)_list).CopyTo(array, index);
        public override IEnumerator GetEnumerator() => _list.GetEnumerator();
        protected override DbParameter GetParameter(int index) => _list[index];
        protected override DbParameter GetParameter(string parameterName) => _list[IndexOf(parameterName)];

        public override int IndexOf(object value) => _list.IndexOf((DbParameter)value);
        public override int IndexOf(string parameterName)
        {
            for (int i = 0; i < _list.Count; i++)
            {
                if (string.Equals(_list[i].ParameterName, parameterName, StringComparison.Ordinal)) return i;
            }
            return -1;
        }

        public override void Insert(int index, object value)
        {
            var p = (DbParameter)value;
            _list.Insert(index, p);
            AttachParent(p);
        }

        public override void Remove(object value)
        {
            RemoveCalls++;
            var p = (DbParameter)value;
            _list.Remove(p);
            DetachParent(p);
        }

        public override void RemoveAt(int index)
        {
            var p = _list[index];
            _list.RemoveAt(index);
            DetachParent(p);
        }

        public override void RemoveAt(string parameterName) => RemoveAt(IndexOf(parameterName));

        protected override void SetParameter(int index, DbParameter value) => _list[index] = value;
        protected override void SetParameter(string parameterName, DbParameter value)
            => _list[IndexOf(parameterName)] = value;
    }
}
