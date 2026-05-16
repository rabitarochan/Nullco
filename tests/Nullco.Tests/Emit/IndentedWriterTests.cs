using Nullco.Emit;

namespace Nullco.Tests.Emit;

public class IndentedWriterTests
{
    [Fact]
    public void WriteLine_writes_text_with_LF_line_ending()
    {
        var writer = new IndentedWriter();

        writer.WriteLine("foo");

        Assert.Equal("foo\n", writer.ToString());
    }

    [Fact]
    public void WriteLine_with_no_argument_writes_blank_line_without_indent()
    {
        var writer = new IndentedWriter();
        writer.Indent();

        writer.WriteLine();

        Assert.Equal("\n", writer.ToString());
    }

    [Fact]
    public void Indent_then_WriteLine_writes_indented_line()
    {
        var writer = new IndentedWriter();

        writer.Indent().WriteLine("foo");

        Assert.Equal("    foo\n", writer.ToString());
    }

    [Fact]
    public void Indent_size_can_be_customized()
    {
        var writer = new IndentedWriter(indentSize: 2);

        writer.Indent().WriteLine("foo");

        Assert.Equal("  foo\n", writer.ToString());
    }

    [Fact]
    public void Multiple_WriteLine_apply_indent_to_each_line()
    {
        var writer = new IndentedWriter();

        writer.Indent()
              .WriteLine("a")
              .WriteLine("b")
              .Dedent()
              .WriteLine("c");

        Assert.Equal("    a\n    b\nc\n", writer.ToString());
    }

    [Fact]
    public void Write_emits_indent_only_at_line_start_within_same_line()
    {
        var writer = new IndentedWriter();

        writer.Indent().Write("a").Write("b").Write("c");

        Assert.Equal("    abc", writer.ToString());
    }

    [Fact]
    public void WriteLine_after_Write_completes_the_line_without_new_indent()
    {
        var writer = new IndentedWriter();

        writer.Indent().Write("a").WriteLine("b");

        Assert.Equal("    ab\n", writer.ToString());
    }

    [Fact]
    public void Next_line_after_WriteLine_receives_indent_again()
    {
        var writer = new IndentedWriter();

        writer.Indent().Write("a").WriteLine("b").Write("c");

        Assert.Equal("    ab\n    c", writer.ToString());
    }

    [Fact]
    public void Dedent_at_zero_depth_throws()
    {
        var writer = new IndentedWriter();

        Assert.Throws<ArgumentOutOfRangeException>(() => writer.Dedent());
    }

    [Fact]
    public void Nested_Indent_and_Dedent_balance_correctly()
    {
        var writer = new IndentedWriter();

        writer.WriteLine("a")
              .Indent()
              .WriteLine("b")
              .Indent()
              .WriteLine("c")
              .Dedent()
              .WriteLine("d")
              .Dedent()
              .WriteLine("e");

        Assert.Equal("a\n    b\n        c\n    d\ne\n", writer.ToString());
    }

    [Fact]
    public void BeginBlock_emits_open_brace_indents_body_and_closes_brace()
    {
        var writer = new IndentedWriter();

        writer.WriteLine("class C");
        using (writer.BeginBlock())
        {
            writer.WriteLine("int x;");
        }

        Assert.Equal("class C\n{\n    int x;\n}\n", writer.ToString());
    }

    [Fact]
    public void BeginScope_indents_body_and_dedents_on_dispose()
    {
        var writer = new IndentedWriter();

        writer.WriteLine("a");
        using (writer.BeginScope())
        {
            writer.WriteLine("b");
        }
        writer.WriteLine("c");

        Assert.Equal("a\n    b\nc\n", writer.ToString());
    }

    [Fact]
    public void BeginBlock_nests_correctly()
    {
        var writer = new IndentedWriter();

        writer.WriteLine("class C");
        using (writer.BeginBlock())
        {
            writer.WriteLine("void M()");
            using (writer.BeginBlock())
            {
                writer.WriteLine("return;");
            }
        }

        var expected =
            "class C\n" +
            "{\n" +
            "    void M()\n" +
            "    {\n" +
            "        return;\n" +
            "    }\n" +
            "}\n";
        Assert.Equal(expected, writer.ToString());
    }
}
