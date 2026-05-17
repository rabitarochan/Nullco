using System.Data;
using Nullco.Dialects;

namespace Nullco.Tests.Dialects;

public class TypeMappingTests
{
    [Fact]
    public void TypeMapping_record_carries_DbType_NativeTypeName_StorageKind()
    {
        // v3.1 N-6: TypeMapping は (System.Data.DbType, NativeTypeName string, StorageKind) の 3-field record。
        var mapping = new TypeMapping(DbType.Int32, "INTEGER", TypeStorageKind.Native);

        Assert.Equal(DbType.Int32, mapping.DbType);
        Assert.Equal("INTEGER", mapping.NativeTypeName);
        Assert.Equal(TypeStorageKind.Native, mapping.StorageKind);
    }

    [Fact]
    public void TypeMapping_value_equality_compares_all_three_fields()
    {
        // record の構造的等価性。 NativeTypeName が違えば等しくない。
        var a = new TypeMapping(DbType.String, "TEXT", TypeStorageKind.Native);
        var b = new TypeMapping(DbType.String, "TEXT", TypeStorageKind.Native);
        var c = new TypeMapping(DbType.String, "nvarchar", TypeStorageKind.Native);

        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
    }
}
