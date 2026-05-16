using Nullco.Models;

namespace Nullco.Tests.Models;

public class EntityColumnBindingTests
{
    [Fact]
    public void EntityColumnBinding_carries_IsEnum_flag()
    {
        var col = new EntityColumnBinding(
            ColumnName: "status",
            MemberName: "Status",
            MemberTypeFullName: "Sample.UserStatus",
            IsNullable: false,
            IsEnum: true);

        Assert.True(col.IsEnum);
    }

    [Fact]
    public void EntityColumnBinding_IsEnum_defaults_to_false()
    {
        var col = new EntityColumnBinding(
            ColumnName: "id",
            MemberName: "Id",
            MemberTypeFullName: "int",
            IsNullable: false);

        Assert.False(col.IsEnum);
    }
}
