using System.Data;

namespace Nullco.Dialects;

internal enum TypeStorageKind
{
    Native,
    TextStored,
    IntegerStored,
    BlobStored,
}

// v3.1 N-6: DbType は型安全な System.Data.DbType、 NativeTypeName は dialect 固有 SQL 型名。
internal sealed record TypeMapping(DbType DbType, string NativeTypeName, TypeStorageKind StorageKind);
