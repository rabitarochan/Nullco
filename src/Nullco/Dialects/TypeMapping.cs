using System.Data;

namespace Nullco.Dialects;

internal enum TypeStorageKind
{
    Native,
    TextStored,
    IntegerStored,
    BlobStored,
    /// <summary>driver が DateOnly / TimeOnly を受け付けないため、 DateTime / TimeSpan で受け渡す。</summary>
    DateTimeStored,
}

// v3.1 N-6: DbType は型安全な System.Data.DbType、 NativeTypeName は dialect 固有 SQL 型名。
internal sealed record TypeMapping(DbType DbType, string NativeTypeName, TypeStorageKind StorageKind);
