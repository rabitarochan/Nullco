using Nullco.Models;

namespace Nullco.Tests.Models;

public class EquatableArrayTests
{
    [Fact]
    public void Arrays_with_same_elements_are_equal()
    {
        var a = new EquatableArray<string>(new[] { "x", "y" });
        var b = new EquatableArray<string>(new[] { "x", "y" });

        Assert.True(a.Equals(b));
        Assert.True(a == b);
        Assert.False(a != b);
    }

    [Fact]
    public void Arrays_with_different_elements_are_not_equal()
    {
        var a = new EquatableArray<string>(new[] { "x", "y" });
        var b = new EquatableArray<string>(new[] { "x", "z" });

        Assert.False(a.Equals(b));
        Assert.False(a == b);
        Assert.True(a != b);
    }

    [Fact]
    public void Arrays_with_different_lengths_are_not_equal()
    {
        var a = new EquatableArray<string>(new[] { "x" });
        var b = new EquatableArray<string>(new[] { "x", "y" });

        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Equal_arrays_have_equal_hash_codes()
    {
        var a = new EquatableArray<string>(new[] { "x", "y" });
        var b = new EquatableArray<string>(new[] { "x", "y" });

        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    [Fact]
    public void Default_is_equal_to_Empty()
    {
        EquatableArray<string> defaulted = default;

        Assert.Equal(EquatableArray<string>.Empty, defaulted);
        Assert.Equal(0, defaulted.Length);
        Assert.Equal(EquatableArray<string>.Empty.GetHashCode(), defaulted.GetHashCode());
    }

    [Fact]
    public void Enumerates_elements_in_order()
    {
        var array = new EquatableArray<string>(new[] { "x", "y", "z" });

        Assert.Equal(new[] { "x", "y", "z" }, array.ToArray());
    }

    [Fact]
    public void Nested_in_record_struct_propagates_value_equality()
    {
        var a = new Holder(new EquatableArray<string>(new[] { "x", "y" }));
        var b = new Holder(new EquatableArray<string>(new[] { "x", "y" }));
        var c = new Holder(new EquatableArray<string>(new[] { "x", "z" }));

        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
    }

    private readonly record struct Holder(EquatableArray<string> Items);
}
