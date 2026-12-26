using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Text;

namespace Nullco.Abstractions;

/// <summary>SQL 文字列と、 parameter の値。</summary>
internal sealed class SqlText(RelationalDialect dialect)
{
    private readonly StringBuilder _sql = new();
    private readonly List<(string Name, ColumnCodec Codec, object? Value)> _parameters = new();

    public RelationalDialect Dialect { get; } = dialect;

    public StringBuilder Builder => _sql;

    public SqlText Append(string text)
    {
        _sql.Append(text);
        return this;
    }

    public SqlText AppendParameter(ColumnCodec codec, object? value)
    {
        var name = Dialect.ParameterPrefix + "p" + _parameters.Count.ToString(CultureInfo.InvariantCulture);
        _sql.Append(name);
        return Bind(name, codec, value);
    }

    /// <summary>SQL に既に書かれている parameter の値を渡す。</summary>
    public SqlText Bind(string name, ColumnCodec codec, object? value)
    {
        _parameters.Add((name, codec, value));
        return this;
    }

    public void ApplyTo(DbCommand command)
    {
        command.CommandText = _sql.ToString();
        foreach (var (name, codec, value) in _parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            codec.Bind(parameter, value);
            command.Parameters.Add(parameter);
        }
    }
}
