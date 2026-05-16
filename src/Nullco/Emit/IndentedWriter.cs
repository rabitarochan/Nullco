using System;
using System.Text;

namespace Nullco.Emit;

internal sealed class IndentedWriter
{
    private const string NewLine = "\n";

    private readonly StringBuilder _buffer = new();
    private readonly string _indentUnit;
    private int _depth;
    private bool _atLineStart = true;

    public IndentedWriter(int indentSize = 4, char indentChar = ' ')
    {
        if (indentSize < 0)
            throw new ArgumentOutOfRangeException(nameof(indentSize));

        _indentUnit = new string(indentChar, indentSize);
    }

    public IndentedWriter Indent()
    {
        _depth++;
        return this;
    }

    public IndentedWriter Dedent()
    {
        if (_depth == 0)
            throw new ArgumentOutOfRangeException(nameof(_depth), "Cannot dedent below zero.");

        _depth--;
        return this;
    }

    public IndentedWriter Write(string text)
    {
        if (text.Length == 0)
            return this;

        WriteIndentIfNeeded();
        _buffer.Append(text);
        return this;
    }

    public IndentedWriter WriteLine()
    {
        _buffer.Append(NewLine);
        _atLineStart = true;
        return this;
    }

    public IndentedWriter WriteLine(string text)
    {
        if (text.Length > 0)
        {
            WriteIndentIfNeeded();
            _buffer.Append(text);
        }

        _buffer.Append(NewLine);
        _atLineStart = true;
        return this;
    }

    public IDisposable BeginScope() => new ScopeHandle(this);

    public IDisposable BeginBlock()
    {
        WriteLine("{");
        Indent();
        return new BlockHandle(this);
    }

    public override string ToString() => _buffer.ToString();

    private void WriteIndentIfNeeded()
    {
        if (!_atLineStart)
            return;

        for (int i = 0; i < _depth; i++)
            _buffer.Append(_indentUnit);

        _atLineStart = false;
    }

    private sealed class ScopeHandle : IDisposable
    {
        private readonly IndentedWriter _writer;
        private bool _disposed;

        public ScopeHandle(IndentedWriter writer)
        {
            _writer = writer;
            _writer.Indent();
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            _writer.Dedent();
        }
    }

    private sealed class BlockHandle : IDisposable
    {
        private readonly IndentedWriter _writer;
        private bool _disposed;

        public BlockHandle(IndentedWriter writer)
        {
            _writer = writer;
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            _writer.Dedent();
            _writer.WriteLine("}");
        }
    }
}
