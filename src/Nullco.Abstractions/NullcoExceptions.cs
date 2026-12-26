using System;

namespace Nullco.Abstractions;

/// <summary>Nullco の集約操作が投げる例外の基底型。</summary>
public class NullcoDataException : Exception
{
    public NullcoDataException(string message)
        : base(message)
    {
    }

    public NullcoDataException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>version 列の不一致。 読み込み後に別の処理が同じ集約を更新または削除している。</summary>
public sealed class OptimisticLockingException : NullcoDataException
{
    public OptimisticLockingException(string message)
        : base(message)
    {
    }
}

/// <summary>更新対象の行が存在しない。</summary>
public sealed class EntityNotFoundException : NullcoDataException
{
    public EntityNotFoundException(string message)
        : base(message)
    {
    }
}

/// <summary>1 件を期待した query の結果が 0 件または複数件だった。</summary>
public sealed class IncorrectResultSizeException : NullcoDataException
{
    public IncorrectResultSizeException(string message)
        : base(message)
    {
    }
}
