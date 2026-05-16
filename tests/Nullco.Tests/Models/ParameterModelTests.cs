using Nullco.Models;

namespace Nullco.Tests.Models;

public class ParameterModelTests
{
    [Fact]
    public void ParameterModel_carries_IsEnum_flag()
    {
        var p = new ParameterModel(
            Name: "status",
            TypeFullName: "Sample.Status",
            Kind: ParameterKind.Scalar,
            IsNullable: false,
            ExpandedProperties: EquatableArray<PocoPropertyBinding>.Empty,
            IsEnum: true);

        Assert.True(p.IsEnum);
    }

    [Fact]
    public void ParameterModel_IsEnum_defaults_to_false()
    {
        var p = new ParameterModel("id", "int", ParameterKind.Scalar, IsNullable: false);

        Assert.False(p.IsEnum);
    }

    [Fact]
    public void PocoPropertyBinding_carries_IsEnum_flag()
    {
        var b = new PocoPropertyBinding(
            SqlName: "status",
            AccessExpression: "user.Status",
            TypeFullName: "Sample.Status",
            IsNullable: false,
            PropertyName: "Status",
            IsEnum: true);

        Assert.True(b.IsEnum);
    }

    [Fact]
    public void PocoPropertyBinding_IsEnum_defaults_to_false()
    {
        var b = new PocoPropertyBinding("id", "u.Id", "int", IsNullable: false);

        Assert.False(b.IsEnum);
    }

    [Fact]
    public void ParameterModel_IsStructuralFragment_defaults_to_false()
    {
        var p = new ParameterModel("id", "int", ParameterKind.Scalar, IsNullable: false);

        Assert.False(p.IsStructuralFragment);
    }

    [Fact]
    public void ParameterModel_carries_IsStructuralFragment_flag_when_set()
    {
        var p = new ParameterModel(
            Name: "orderBy",
            TypeFullName: "string",
            Kind: ParameterKind.Scalar,
            IsNullable: false,
            ExpandedProperties: EquatableArray<PocoPropertyBinding>.Empty,
            IsEnum: false,
            IsStructuralFragment: true);

        Assert.True(p.IsStructuralFragment);
    }
}
