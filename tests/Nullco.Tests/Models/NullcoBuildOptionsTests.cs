using Nullco.Models;

namespace Nullco.Tests.Models;

public class NullcoBuildOptionsTests
{
    [Fact]
    public void Empty_yields_null_DefaultDialect_and_NamingConvention()
    {
        var options = NullcoBuildOptions.Empty;

        Assert.Null(options.DefaultDialect);
        Assert.Null(options.NamingConvention);
    }

    [Fact]
    public void Two_instances_with_same_values_are_equal()
    {
        var a = new NullcoBuildOptions(DefaultDialect: "Sqlite", NamingConvention: "snake_case");
        var b = new NullcoBuildOptions(DefaultDialect: "Sqlite", NamingConvention: "snake_case");

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    [Fact]
    public void Different_DefaultDialect_makes_instances_unequal()
    {
        var a = new NullcoBuildOptions(DefaultDialect: "Sqlite", NamingConvention: null);
        var b = new NullcoBuildOptions(DefaultDialect: "PostgreSql", NamingConvention: null);

        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Empty_ConfigureAwait_defaults_to_false()
    {
        // Default = false → 生成コードでは .ConfigureAwait(false) を付与する
        Assert.False(NullcoBuildOptions.Empty.ConfigureAwait);
    }
}
