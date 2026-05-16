namespace Nullco.Dialects;

internal enum TypeStorageKind
{
    Native,
    TextStored,
    IntegerStored,
    BlobStored,
}

internal sealed record TypeMapping(string DbType, TypeStorageKind StorageKind);
