using Nullco.Dialects;
using Nullco.Emit;
using Nullco.Models;

namespace Nullco.Tests.Emit;

/// <summary>
/// v3.4 PR#26: 動的 WHERE 拡張 (複合条件 + {{else}}) の emit テスト。
/// C# 化された条件式の構造、 else ブロックの emit、 binding gate の構築を検証する。
/// </summary>
public class DynamicWhereCompoundEmitTests
{
    private static EntityShapeModel UserEntity() =>
        new(
            TypeFullName: "Sample.User",
            ConstructionMode: EntityConstructionMode.PositionalRecord,
            Columns: new EquatableArray<EntityColumnBinding>(new[]
            {
                new EntityColumnBinding("id", "Id", "int", IsNullable: false),
                new EntityColumnBinding("name", "Name", "string", IsNullable: true),
                new EntityColumnBinding("email", "Email", "string", IsNullable: true),
            }));

    private static MethodSignatureParameter DataSig(string name, string type, bool isNullable = false) =>
        new(name, type, isNullable, MethodSignatureParameterRole.Data, HasEnumeratorCancellation: false, DefaultValueLiteral: null);

    private static QueryMethodModel BuildMethod(string sql, params (string Name, string Type, bool IsNullable)[] ps)
    {
        var pmodels = new ParameterModel[ps.Length];
        var sigs = new MethodSignatureParameter[ps.Length];
        for (var i = 0; i < ps.Length; i++)
        {
            pmodels[i] = new ParameterModel(ps[i].Name, ps[i].Type, ParameterKind.Scalar, IsNullable: ps[i].IsNullable);
            sigs[i] = DataSig(ps[i].Name, ps[i].Type, isNullable: ps[i].IsNullable);
        }
        return new QueryMethodModel(
            MethodName: "Search",
            Sql: sql,
            ReturnShape: new ReturnShape(ReturnShapeKind.Collection, "Sample.User", IsAsync: false, IsNullable: false, IsCollection: true),
            Entity: UserEntity(),
            Parameters: new EquatableArray<ParameterModel>(pmodels),
            SignatureParameters: new EquatableArray<MethodSignatureParameter>(sigs),
            CancellationTokenParamName: null,
            TransactionParamName: null,
            DialectTypeName: null,
            Location: default);
    }

    // ---------- 複合条件 (&& / || / !) ----------

    [Fact]
    public void Emits_And_condition_with_parentheses()
    {
        var sql = "SELECT id, name, email FROM users WHERE 1=1 "
                + "{{if name != null && email != null}} AND name = @name AND email = @email {{/if}}";
        var method = BuildMethod(sql,
            ("name", "string", true),
            ("email", "string", true));

        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, method, DefaultDialect.Instance, "_connection");
        var output = writer.ToString();

        Assert.Contains("if ((name != null) && (email != null))", output);
        Assert.Contains("__sb.Append(\" AND name = @name AND email = @email \");", output);
    }

    [Fact]
    public void Emits_Or_condition_with_parentheses()
    {
        var sql = "SELECT id FROM users WHERE 1=1 "
                + "{{if name != null || email != null}} AND (name = @name OR email = @email) {{/if}}";
        var method = BuildMethod(sql,
            ("name", "string", true),
            ("email", "string", true));

        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, method, DefaultDialect.Instance, "_connection");
        var output = writer.ToString();

        Assert.Contains("if ((name != null) || (email != null))", output);
    }

    [Fact]
    public void Emits_Not_condition()
    {
        var sql = "SELECT id FROM users WHERE 1=1 "
                + "{{if !(name == null)}} AND name = @name {{/if}}";
        var method = BuildMethod(sql, ("name", "string", true));

        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, method, DefaultDialect.Instance, "_connection");
        var output = writer.ToString();

        Assert.Contains("if (!((name == null)))", output);
    }

    [Fact]
    public void Emits_precedence_with_explicit_parens()
    {
        // (a || b) && c
        var sql = "SELECT id FROM users WHERE 1=1 "
                + "{{if (name != null || email != null) && id > 0}} AND id = @id {{/if}}";
        var method = BuildMethod(sql,
            ("name", "string", true),
            ("email", "string", true),
            ("id", "int", false));

        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, method, DefaultDialect.Instance, "_connection");
        var output = writer.ToString();

        // 構造: And(Group(Or(name,email)), id>0)
        //   Group  →  "(<inner>)"
        //   Or     →  "(left) || (right)"
        //   And    →  "(left) && (right)"
        // よって全体は ((( name != null ) || ( email != null ))) && (id > 0)、 if (...) で囲む。
        Assert.Contains("if ((((name != null) || (email != null))) && (id > 0))", output);
    }

    // ---------- {{else}} ----------

    [Fact]
    public void Emits_else_branch_as_csharp_else()
    {
        var sql = "SELECT id FROM users WHERE 1=1 "
                + "{{if name != null}} AND name = @name {{else}} AND name IS NULL {{/if}}";
        var method = BuildMethod(sql, ("name", "string", true));

        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, method, DefaultDialect.Instance, "_connection");
        var output = writer.ToString();

        Assert.Contains("if (name != null)", output);
        Assert.Contains("__sb.Append(\" AND name = @name \");", output);
        Assert.Contains("else", output);
        Assert.Contains("__sb.Append(\" AND name IS NULL \");", output);
    }

    [Fact]
    public void Emits_no_else_keyword_when_else_branch_absent()
    {
        // {{else}} 無しの場合は従来通り if のみ
        var sql = "SELECT id FROM users WHERE 1=1 "
                + "{{if name != null}} AND name = @name {{/if}}";
        var method = BuildMethod(sql, ("name", "string", true));

        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, method, DefaultDialect.Instance, "_connection");
        var output = writer.ToString();

        Assert.Contains("if (name != null)", output);
        // else が出てこないことを確認 (生成コードに "else" という文字列が含まれないこと)
        Assert.DoesNotContain("else\n", output);
        Assert.DoesNotContain("else\r\n", output);
        Assert.DoesNotContain("else ", output);
    }

    // ---------- binding gate ----------

    [Fact]
    public void Then_branch_placeholder_is_bound_inside_if_only()
    {
        // @name は then のみ
        var sql = "SELECT id FROM users WHERE 1=1 "
                + "{{if name != null}} AND name = @name {{else}} AND name IS NULL {{/if}}";
        var method = BuildMethod(sql, ("name", "string", true));

        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, method, DefaultDialect.Instance, "_connection");
        var output = writer.ToString();

        // binding gate は (name != null) で実行 (then だけで参照されているため)
        // bind 用の if 構造を確認
        Assert.Contains("if ((name != null))", output);
        Assert.Contains("pName.ParameterName = \"@name\";", output);
    }

    [Fact]
    public void Else_only_placeholder_is_bound_under_negation()
    {
        // @fallback は else だけで使用 → !(cond) で gate
        var sql = "SELECT id FROM users WHERE 1=1 "
                + "{{if name != null}} AND name = @name {{else}} AND name = @fallback {{/if}}";
        var method = BuildMethod(sql,
            ("name", "string", true),
            ("fallback", "string", true));

        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, method, DefaultDialect.Instance, "_connection");
        var output = writer.ToString();

        // gate = !(expr) where expr emit is "name != null" (Comparison は括弧なし emit)
        Assert.Contains("if (!(name != null))", output);
        Assert.Contains("pFallback.ParameterName = \"@fallback\";", output);
    }

    [Fact]
    public void Placeholder_in_both_then_and_else_is_bound_unconditionally()
    {
        // @x が then / else 両方で使用 → gate 不要 (常に bind)
        var sql = "SELECT id FROM users WHERE 1=1 "
                + "{{if name != null}} AND x = @x AND name = @name {{else}} AND x = @x {{/if}}";
        var method = BuildMethod(sql,
            ("name", "string", true),
            ("x", "int", false));

        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, method, DefaultDialect.Instance, "_connection");
        var output = writer.ToString();

        Assert.Contains("pX.ParameterName = \"@x\";", output);
        // @x の bind の周りに、 then/else の条件文 (name != null 等) を伴う if は無いはず。
        // ただし @name は then のみで使用 → if (name != null) が出る (それは @name 用)。
        // ここでは @x の bind 文の直前行が "if (...)" でないこと、 もしくは無条件であることをラフに確認。
        // 簡易確認: __sb 展開とは別に pX. が if-block 内ではないライン位置。
        // ここでは pX の bind の直前 5 行に "if (" が無いこと
        var lines = output.Split('\n');
        var pxIdx = System.Array.FindIndex(lines, l => l.Contains("pX.ParameterName = \"@x\";"));
        Assert.True(pxIdx > 0);
        var sawIfImmediatelyAbove = false;
        for (var i = pxIdx - 1; i >= System.Math.Max(0, pxIdx - 3); i--)
        {
            // CreateParameter() より上に "if (" 行があるかチェック
            if (lines[i].TrimStart().StartsWith("if (", System.StringComparison.Ordinal))
            {
                sawIfImmediatelyAbove = true;
                break;
            }
        }
        Assert.False(sawIfImmediatelyAbove, "@x bind should be unconditional (it appears in both then and else)");
    }

    [Fact]
    public void Compound_then_branch_uses_compound_gate_for_binding()
    {
        // @name は (a != null && b != null) の then のみで参照
        var sql = "SELECT id FROM users WHERE 1=1 "
                + "{{if a != null && b != null}} AND name = @name {{/if}}";
        var method = BuildMethod(sql,
            ("a", "string", true),
            ("b", "string", true),
            ("name", "string", true));

        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, method, DefaultDialect.Instance, "_connection");
        var output = writer.ToString();

        // SB 展開 if と binding gate if の両方で同じ複合条件が emit される
        Assert.Contains("if ((a != null) && (b != null))", output);
        Assert.Contains("pName.ParameterName = \"@name\";", output);
    }

    [Fact]
    public void Group_inside_condition_is_emitted_with_extra_parens()
    {
        // (a || b) && c → 生成: ((a || b)) && (c) のような出力 (Group 用括弧 + And の安全括弧)
        var sql = "SELECT id FROM users WHERE 1=1 "
                + "{{if (a != null || b != null) && c != null}} AND y = @y {{/if}}";
        var method = BuildMethod(sql,
            ("a", "string", true),
            ("b", "string", true),
            ("c", "string", true),
            ("y", "int", false));

        var writer = new IndentedWriter();
        MethodEmitter.Emit(writer, method, DefaultDialect.Instance, "_connection");
        var output = writer.ToString();

        Assert.Contains("(((a != null) || (b != null))) && (c != null)", output);
    }
}
