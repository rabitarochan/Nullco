using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Text;

namespace Nullco.Abstractions;

/// <summary>SQL 文字列と、 出現順の parameter 値。</summary>
internal sealed class SqlText(RelationalDialect dialect)
{
    private readonly StringBuilder _sql = new();
    private readonly List<(ColumnCodec Codec, object? Value)> _parameters = new();

    public RelationalDialect Dialect { get; } = dialect;

    public StringBuilder Builder => _sql;

    public SqlText Append(string text)
    {
        _sql.Append(text);
        return this;
    }

    public SqlText AppendColumn(string quotedTable, string column)
    {
        _sql.Append(quotedTable).Append('.').Append(Dialect.Quote(column));
        return this;
    }

    public SqlText AppendParameter(ColumnCodec codec, object? value)
    {
        _sql.Append(ParameterName(_parameters.Count));
        _parameters.Add((codec, value));
        return this;
    }

    public void ApplyTo(DbCommand command)
    {
        command.CommandText = _sql.ToString();
        for (var i = 0; i < _parameters.Count; i++)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = ParameterName(i);
            _parameters[i].Codec.Bind(parameter, _parameters[i].Value);
            command.Parameters.Add(parameter);
        }
    }

    private string ParameterName(int index)
        => Dialect.ParameterPrefix + "p" + index.ToString(CultureInfo.InvariantCulture);
}
