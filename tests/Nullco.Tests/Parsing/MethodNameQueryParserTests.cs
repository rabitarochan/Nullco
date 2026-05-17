using Nullco.Dialects;
using Nullco.Models;
using Nullco.Naming;
using Nullco.Parsing;

namespace Nullco.Tests.Parsing;

public class MethodNameQueryParserTests
{
    private static EntityShapeModel UserEntity(string? tableName = "users")
    {
        var cols = new[]
        {
            new EntityColumnBinding("id", "Id", "int", IsNullable: false),
            new EntityColumnBinding("name", "Name", "string", IsNullable: false),
            new EntityColumnBinding("email", "Email", "string", IsNullable: true),
            new EntityColumnBinding("status", "Status", "string", IsNullable: false),
            new EntityColumnBinding("category", "Category", "string", IsNullable: false),
            new EntityColumnBinding("created_at", "CreatedAt", "System.DateTime", IsNullable: false),
        };
        return new EntityShapeModel(
            TypeFullName: "Sample.User",
            ConstructionMode: EntityConstructionMode.PositionalRecord,
            Columns: new EquatableArray<EntityColumnBinding>(cols),
            TableName: tableName);
    }

    private static MethodNameQueryParser.MethodParam P(string name) => new(name, "string");

    [Fact]
    public void Parse_returns_null_for_unrecognized_verb()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "DoSomething",
            parameters: new[] { P("email") },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.Null(result);
    }

    [Fact]
    public void Parse_FindByEmail_generates_select_where()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByEmail",
            parameters: new[] { P("email") },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.Equal(
            "SELECT id, name, email, status, category, created_at FROM users WHERE email = @email",
            result!.Value.Sql);
        Assert.Single(result.Value.Parameters);
        Assert.Equal("email", result.Value.Parameters[0].ParamName);
        Assert.Equal("email", result.Value.Parameters[0].ColumnName);
    }

    [Fact]
    public void Parse_FindByStatusAndCategory_generates_AND()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByStatusAndCategory",
            parameters: new[] { P("status"), P("category") },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.Equal(
            "SELECT id, name, email, status, category, created_at FROM users WHERE status = @status AND category = @category",
            result!.Value.Sql);
        Assert.Equal(2, result.Value.Parameters.Length);
    }

    [Fact]
    public void Parse_FindByStatusOrCategory_generates_OR()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByStatusOrCategory",
            parameters: new[] { P("status"), P("category") },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE status = @status OR category = @category", result!.Value.Sql);
    }

    [Fact]
    public void Parse_CountByStatus_generates_count()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "CountByStatus",
            parameters: new[] { P("status") },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.Equal("SELECT COUNT(*) FROM users WHERE status = @status", result!.Value.Sql);
    }

    [Fact]
    public void Parse_DeleteByEmail_generates_delete()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "DeleteByEmail",
            parameters: new[] { P("email") },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.Equal("DELETE FROM users WHERE email = @email", result!.Value.Sql);
    }

    [Fact]
    public void Parse_FindByEmailOrderByCreatedAt_generates_ORDER_BY_ASC()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByEmailOrderByCreatedAt",
            parameters: new[] { P("email") },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE email = @email ORDER BY created_at ASC", result!.Value.Sql);
    }

    [Fact]
    public void Parse_FindByEmailOrderByCreatedAtDesc_generates_DESC()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByEmailOrderByCreatedAtDesc",
            parameters: new[] { P("email") },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("ORDER BY created_at DESC", result!.Value.Sql);
    }

    [Fact]
    public void Parse_Top10ByEmail_generates_LIMIT_10()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "Top10ByEmail",
            parameters: new[] { P("email") },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE email = @email LIMIT 10", result!.Value.Sql);
    }

    [Fact]
    public void Parse_FirstByEmail_generates_LIMIT_1()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FirstByEmail",
            parameters: new[] { P("email") },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE email = @email LIMIT 1", result!.Value.Sql);
    }

    [Fact]
    public void Parse_uses_NullcoTable_explicit_name_when_present()
    {
        // entity.TableName = "app_users" (explicit override) を優先
        var entity = UserEntity(tableName: "app_users");
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByEmail",
            parameters: new[] { P("email") },
            entity: entity,
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.Contains("FROM app_users", result!.Value.Sql);
    }

    [Fact]
    public void Parse_falls_back_to_classname_snake_case_when_NullcoTable_absent()
    {
        var entity = UserEntity(tableName: null);
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByEmail",
            parameters: new[] { P("email") },
            entity: entity,
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "UserAccount");

        Assert.NotNull(result);
        // class 名 "UserAccount" → snake_case で "user_account" (複数形化はしない)
        Assert.Contains("FROM user_account", result!.Value.Sql);
    }

    [Fact]
    public void Parse_uses_NullcoColumn_explicit_override_when_present()
    {
        // entity.Columns に ExplicitColumnName を持たせた場合: parser は ColumnName をそのまま使う
        var cols = new[]
        {
            new EntityColumnBinding("id", "Id", "int", IsNullable: false),
            new EntityColumnBinding("mail_addr", "Email", "string", IsNullable: true, ExplicitColumnName: "mail_addr"),
        };
        var entity = new EntityShapeModel(
            TypeFullName: "Sample.User",
            ConstructionMode: EntityConstructionMode.PositionalRecord,
            Columns: new EquatableArray<EntityColumnBinding>(cols),
            TableName: "users");

        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByEmail",
            parameters: new[] { P("email") },
            entity: entity,
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.Contains("WHERE mail_addr = @email", result!.Value.Sql);
    }

    [Fact]
    public void Parse_GetById_generates_select_where()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "GetById",
            parameters: new[] { new MethodNameQueryParser.MethodParam("id", "int") },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("FROM users WHERE id = @id", result!.Value.Sql);
    }

    [Fact]
    public void Parse_Top10ByStatusOrderByCreatedAtDesc_chains_modifiers()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "Top10ByStatusOrderByCreatedAtDesc",
            parameters: new[] { P("status") },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE status = @status ORDER BY created_at DESC LIMIT 10", result!.Value.Sql);
    }

    [Fact]
    public void Parse_returns_null_when_predicate_has_no_matching_parameter()
    {
        // FindByEmail だが引数名が "addr" → 名前ベース一致が取れず derivation 不可
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByEmail",
            parameters: new[] { P("addr") },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.Null(result);
    }

    [Fact]
    public void Parse_returns_null_when_predicate_property_not_on_entity()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByUnknownColumn",
            parameters: new[] { P("unknownColumn") },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.Null(result);
    }

    // v3.2 N-8: SplitPredicates の Trie リファクタ後も以下の境界事故が起きないことを担保する三角測量テスト

    [Fact]
    public void Parse_FindByStatusOrCategoryAndOwner_splits_three_predicates_with_mixed_connectors()
    {
        // entity に Owner 列を追加した上で、 Or → And の混在を順序通り反映できるか
        var cols = new[]
        {
            new EntityColumnBinding("id", "Id", "int", IsNullable: false),
            new EntityColumnBinding("status", "Status", "string", IsNullable: false),
            new EntityColumnBinding("category", "Category", "string", IsNullable: false),
            new EntityColumnBinding("owner", "Owner", "string", IsNullable: false),
        };
        var entity = new EntityShapeModel(
            TypeFullName: "Sample.User",
            ConstructionMode: EntityConstructionMode.PositionalRecord,
            Columns: new EquatableArray<EntityColumnBinding>(cols),
            TableName: "users");

        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByStatusOrCategoryAndOwner",
            parameters: new[] { P("status"), P("category"), P("owner") },
            entity: entity,
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE status = @status OR category = @category AND owner = @owner", result!.Value.Sql);
        Assert.Equal(3, result.Value.Parameters.Length);
    }

    [Fact]
    public void Parse_FindByCreatedAt_does_not_split_inside_uppercase_property_name()
    {
        // "CreatedAt" の中の "At" は And/Or ではないので分割されてはならない。
        // また "CreatedAt" を 1 つのプロパティとして解決できること。
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByCreatedAt",
            parameters: new[] { new MethodNameQueryParser.MethodParam("createdAt", "System.DateTime") },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE created_at = @createdAt", result!.Value.Sql);
        Assert.Single(result.Value.Parameters);
    }
}
