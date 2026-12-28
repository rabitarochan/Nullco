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

    // ============================================================================
    // v3.2 PR#10: Query Derivation 述語拡張 (Between/Like/In/IsNull/IsNotNull/Not/
    //                                       NotLike/NotIn/StartsWith/EndsWith/Contains)
    // ============================================================================

    private static EntityShapeModel ExtendedEntity()
    {
        // CreatedAt は DateTime、 DeletedAt は nullable DateTime、 Age は int
        var cols = new[]
        {
            new EntityColumnBinding("id", "Id", "int", IsNullable: false),
            new EntityColumnBinding("name", "Name", "string", IsNullable: false),
            new EntityColumnBinding("email", "Email", "string", IsNullable: true),
            new EntityColumnBinding("status", "Status", "string", IsNullable: false),
            new EntityColumnBinding("age", "Age", "int", IsNullable: false),
            new EntityColumnBinding("created_at", "CreatedAt", "System.DateTime", IsNullable: false),
            new EntityColumnBinding("deleted_at", "DeletedAt", "System.DateTime?", IsNullable: true),
            new EntityColumnBinding("phone", "Phone", "string", IsNullable: true),
        };
        return new EntityShapeModel(
            TypeFullName: "Sample.User",
            ConstructionMode: EntityConstructionMode.PositionalRecord,
            Columns: new EquatableArray<EntityColumnBinding>(cols),
            TableName: "users");
    }

    // ---- Between ----

    [Fact]
    public void Parse_FindByAgeBetween_uses_BETWEEN_AND_with_two_params()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByAgeBetween",
            parameters: new[] { new MethodNameQueryParser.MethodParam("low", "int"), new MethodNameQueryParser.MethodParam("high", "int") },
            entity: ExtendedEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE age BETWEEN @low AND @high", result!.Value.Sql);
        Assert.Equal(2, result.Value.Parameters.Length);
        Assert.Equal("low", result.Value.Parameters[0].ParamName);
        Assert.Equal("high", result.Value.Parameters[1].ParamName);
    }

    [Fact]
    public void Parse_FindByAgeBetween_with_only_one_param_returns_null()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByAgeBetween",
            parameters: new[] { new MethodNameQueryParser.MethodParam("low", "int") },
            entity: ExtendedEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User",
            out var reason,
            out var _);

        Assert.Null(result);
        Assert.NotNull(reason);
    }

    // ---- Like ----

    [Fact]
    public void Parse_FindByEmailLike_emits_LIKE_user_provides_pattern()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByEmailLike",
            parameters: new[] { P("email") },
            entity: ExtendedEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE email LIKE @email", result!.Value.Sql);
        Assert.Single(result.Value.Parameters);
    }

    // ---- In ----

    [Fact]
    public void Parse_FindByStatusIn_emits_IN_with_collection_placeholder()
    {
        // 引数は IEnumerable<string> だが、 derivation の段階では SQL に "IN (@statuses)" を出すだけで足りる
        // (実 binding は ParameterBinder の InClauseCollection 経路に乗る)。
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByStatusIn",
            parameters: new[] { new MethodNameQueryParser.MethodParam("status", "System.Collections.Generic.IEnumerable<string>") },
            entity: ExtendedEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE status IN (@status)", result!.Value.Sql);
        Assert.Single(result.Value.Parameters);
    }

    // ---- IsNull / IsNotNull ----

    [Fact]
    public void Parse_FindByDeletedAtIsNull_emits_IS_NULL_with_zero_params()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByDeletedAtIsNull",
            parameters: System.Array.Empty<MethodNameQueryParser.MethodParam>(),
            entity: ExtendedEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE deleted_at IS NULL", result!.Value.Sql);
        Assert.Empty(result!.Value.Parameters);
    }

    [Fact]
    public void Parse_FindByDeletedAtIsNotNull_emits_IS_NOT_NULL_with_zero_params()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByDeletedAtIsNotNull",
            parameters: System.Array.Empty<MethodNameQueryParser.MethodParam>(),
            entity: ExtendedEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE deleted_at IS NOT NULL", result!.Value.Sql);
        Assert.Empty(result!.Value.Parameters);
    }

    // ---- Not (= NotEqual) / NotLike / NotIn ----

    [Fact]
    public void Parse_FindByStatusNot_emits_not_equal()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByStatusNot",
            parameters: new[] { P("status") },
            entity: ExtendedEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE status != @status", result!.Value.Sql);
    }

    [Fact]
    public void Parse_FindByEmailNotLike_emits_NOT_LIKE()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByEmailNotLike",
            parameters: new[] { P("email") },
            entity: ExtendedEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE email NOT LIKE @email", result!.Value.Sql);
    }

    [Fact]
    public void Parse_FindByStatusNotIn_emits_NOT_IN()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByStatusNotIn",
            parameters: new[] { new MethodNameQueryParser.MethodParam("status", "System.Collections.Generic.IEnumerable<string>") },
            entity: ExtendedEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE status NOT IN (@status)", result!.Value.Sql);
    }

    // ---- StartsWith / EndsWith / Contains ----

    [Fact]
    public void Parse_FindByNameStartsWith_emits_LIKE_with_wrap_placeholder()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByNameStartsWith",
            parameters: new[] { P("name") },
            entity: ExtendedEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE name LIKE @wrapNameStartsWith ESCAPE '!'", result!.Value.Sql);
        Assert.Single(result!.Value.Parameters);
        Assert.Equal("wrapNameStartsWith", result.Value.Parameters[0].ParamName);
    }

    [Fact]
    public void Parse_FindByNameEndsWith_emits_LIKE_with_wrap_placeholder()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByNameEndsWith",
            parameters: new[] { P("name") },
            entity: ExtendedEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE name LIKE @wrapNameEndsWith ESCAPE '!'", result!.Value.Sql);
    }

    [Fact]
    public void Parse_FindByNameContains_emits_LIKE_with_wrap_placeholder()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByNameContains",
            parameters: new[] { P("name") },
            entity: ExtendedEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE name LIKE @wrapNameContains ESCAPE '!'", result!.Value.Sql);
    }

    [Fact]
    public void Parse_FindByNameStartsWith_emits_wrap_parameter_descriptor()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByNameStartsWith",
            parameters: new[] { P("name") },
            entity: ExtendedEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        // Wrap parameter は SourceParamName="name"、 LocalVarName="wrapNameStartsWith" (v3.4 hotfix-B 以降は letter 始まり)、 Kind=StartsWith
        var wraps = result!.Value.WrapParameters;
        Assert.Single(wraps);
        Assert.Equal("wrapNameStartsWith", wraps[0].LocalVarName);
        Assert.Equal("name", wraps[0].SourceParamName);
        Assert.Equal(DerivedWrapKind.StartsWith, wraps[0].Kind);
    }

    // ============================================================================
    // v3.4 hotfix-B: derivation wrap parameter は letter 始まりにする (Oracle bind 規則準拠)。
    // Before: "__<src><Suffix>" (e.g. "__nameStartsWith") は Oracle ORA-00911 で fail。
    // After : "wrap<PascalSrc><Suffix>" (e.g. "wrapNameStartsWith") で letter 始まり + camelCase。
    // ============================================================================

    [Fact]
    public void Parse_FindByNameStartsWith_uses_letter_prefixed_wrap_local_name()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByNameStartsWith",
            parameters: new[] { P("name") },
            entity: ExtendedEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        // wrap local 名は "wrap" + PascalCase(src) + Suffix で letter 始まり (Oracle bind 名規則準拠)
        var wraps = result!.Value.WrapParameters;
        Assert.Single(wraps);
        Assert.Equal("wrapNameStartsWith", wraps[0].LocalVarName);
        Assert.Equal("name", wraps[0].SourceParamName);
        Assert.Equal(DerivedWrapKind.StartsWith, wraps[0].Kind);
        // SQL placeholder 名と local 名が完全一致すること
        Assert.EndsWith("WHERE name LIKE @wrapNameStartsWith ESCAPE '!'", result.Value.Sql);
        Assert.Equal("wrapNameStartsWith", result.Value.Parameters[0].ParamName);
    }

    [Fact]
    public void Parse_FindByEmailEndsWith_letter_prefixed_wrap_for_EndsWith()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByEmailEndsWith",
            parameters: new[] { P("email") },
            entity: ExtendedEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE email LIKE @wrapEmailEndsWith ESCAPE '!'", result!.Value.Sql);
        Assert.Equal("wrapEmailEndsWith", result.Value.WrapParameters[0].LocalVarName);
    }

    [Fact]
    public void Parse_FindByPhoneContains_letter_prefixed_wrap_for_Contains()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByPhoneContains",
            parameters: new[] { P("phone") },
            entity: ExtendedEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE phone LIKE @wrapPhoneContains ESCAPE '!'", result!.Value.Sql);
        Assert.Equal("wrapPhoneContains", result.Value.WrapParameters[0].LocalVarName);
    }

    [Fact]
    public void Parse_single_char_source_param_pascalizes_first_letter()
    {
        // single-char src 名 "t" → "T" Pascal 化 → "wrapTStartsWith"
        // (entity 側に "T" property を持たせ、 method 引数も "t" にする)
        var cols = new[]
        {
            new EntityColumnBinding("t", "T", "string", IsNullable: false),
        };
        var entity = new EntityShapeModel(
            TypeFullName: "Sample.SingleChar",
            ConstructionMode: EntityConstructionMode.PositionalRecord,
            Columns: new EquatableArray<EntityColumnBinding>(cols),
            TableName: "single_char");

        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByTStartsWith",
            parameters: new[] { P("t") },
            entity: entity,
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "SingleChar");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE t LIKE @wrapTStartsWith ESCAPE '!'", result!.Value.Sql);
        Assert.Equal("wrapTStartsWith", result.Value.WrapParameters[0].LocalVarName);
    }

    [Fact]
    public void Parse_camelCase_source_param_pascalizes_first_letter_only()
    {
        // camelCase src 名 "createdBy" → "CreatedBy" Pascal 化 (= 先頭 1 文字のみ大文字化)
        // → "wrapCreatedByContains" (中間は変更しない)
        var cols = new[]
        {
            new EntityColumnBinding("created_by", "CreatedBy", "string", IsNullable: false),
        };
        var entity = new EntityShapeModel(
            TypeFullName: "Sample.CamelTest",
            ConstructionMode: EntityConstructionMode.PositionalRecord,
            Columns: new EquatableArray<EntityColumnBinding>(cols),
            TableName: "camel_test");

        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByCreatedByContains",
            parameters: new[] { P("createdBy") },
            entity: entity,
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "CamelTest");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE created_by LIKE @wrapCreatedByContains ESCAPE '!'", result!.Value.Sql);
        Assert.Equal("wrapCreatedByContains", result.Value.WrapParameters[0].LocalVarName);
    }

    // ---- 複合 ----

    [Fact]
    public void Parse_FindByAgeBetweenAndStatusEqual_combines_predicates()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByAgeBetweenAndStatus",
            parameters: new[]
            {
                new MethodNameQueryParser.MethodParam("low", "int"),
                new MethodNameQueryParser.MethodParam("high", "int"),
                P("status"),
            },
            entity: ExtendedEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE age BETWEEN @low AND @high AND status = @status", result!.Value.Sql);
    }

    [Fact]
    public void Parse_FindByEmailLikeOrPhoneStartsWith_combines_predicates()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByEmailLikeOrPhoneStartsWith",
            parameters: new[] { P("email"), P("phone") },
            entity: ExtendedEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE email LIKE @email OR phone LIKE @wrapPhoneStartsWith ESCAPE '!'", result!.Value.Sql);
        var wraps = result!.Value.WrapParameters;
        Assert.Single(wraps);
        Assert.Equal("wrapPhoneStartsWith", wraps[0].LocalVarName);
    }

    [Fact]
    public void Parse_FindByDeletedAtIsNullAndStatus_combines_zero_param_with_eq()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByDeletedAtIsNullAndStatus",
            parameters: new[] { P("status") },
            entity: ExtendedEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE deleted_at IS NULL AND status = @status", result!.Value.Sql);
    }

    // ---- エッジケース: プロパティ名が Not/Like 等の prefix と衝突 ----

    // ExtendedEntity に "Notification" 列を持つ entity を用意
    private static EntityShapeModel EntityWithNotification()
    {
        var cols = new[]
        {
            new EntityColumnBinding("id", "Id", "int", IsNullable: false),
            new EntityColumnBinding("notification", "Notification", "string", IsNullable: false),
            new EntityColumnBinding("likely", "Likely", "string", IsNullable: false),
        };
        return new EntityShapeModel(
            TypeFullName: "Sample.User",
            ConstructionMode: EntityConstructionMode.PositionalRecord,
            Columns: new EquatableArray<EntityColumnBinding>(cols),
            TableName: "users");
    }

    [Fact]
    public void Parse_FindByNotification_does_not_split_on_Not()
    {
        // "Notification" 全体を 1 プロパティとして扱う。 Not で切ってはいけない。
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByNotification",
            parameters: new[] { P("notification") },
            entity: EntityWithNotification(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE notification = @notification", result!.Value.Sql);
    }

    [Fact]
    public void Parse_FindByLikely_does_not_split_on_Like()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByLikely",
            parameters: new[] { P("likely") },
            entity: EntityWithNotification(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE likely = @likely", result!.Value.Sql);
    }

    // ---- パラメータ過不足 (NLC013 stub fallback) ----

    [Fact]
    public void Parse_FindByDeletedAtIsNull_with_extra_param_returns_null()
    {
        // IsNull は 0-param。 余分な引数があれば「未使用引数」だが、 derivation は SQL 生成自体は成功する。
        // 「余剰パラメータ」を derivation 失敗とするかは仕様判断: 既存 spec では Equal 述語と method param が
        // 1 対 1 で対応する。 IsNull 系は引数を消費しない。 余剰は ParameterBinder の NLC005 で警告される。
        // よって SQL 生成自体は成功するように振る舞う。
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByDeletedAtIsNull",
            parameters: new[] { P("extra") },
            entity: ExtendedEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE deleted_at IS NULL", result!.Value.Sql);
    }

    // ============================================================================
    // v3.2 PR#11 Part 1: Multi-key OrderBy (ThenBy 連鎖)
    // ============================================================================

    [Fact]
    public void Parse_FindAllOrderByCreatedAtDescThenByNameAsc_emits_two_keys()
    {
        // Find のみ (述語なし) で 2 キー OrderBy を取れること
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindAllOrderByCreatedAtDescThenByName",
            parameters: System.Array.Empty<MethodNameQueryParser.MethodParam>(),
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("ORDER BY created_at DESC, name ASC", result!.Value.Sql);
    }

    [Fact]
    public void Parse_FindByStatusOrderByCreatedAtDescThenByName_chains_after_predicate()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByStatusOrderByCreatedAtDescThenByName",
            parameters: new[] { P("status") },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE status = @status ORDER BY created_at DESC, name ASC", result!.Value.Sql);
    }

    [Fact]
    public void Parse_OrderBy_three_keys_with_mixed_directions()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByStatusOrderByCreatedAtDescThenByCategoryAscThenByName",
            parameters: new[] { P("status") },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE status = @status ORDER BY created_at DESC, category ASC, name ASC", result!.Value.Sql);
    }

    [Fact]
    public void Parse_OrderBy_first_key_default_Asc_second_key_explicit_Desc()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByStatusOrderByCreatedAtThenByNameDesc",
            parameters: new[] { P("status") },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("ORDER BY created_at ASC, name DESC", result!.Value.Sql);
    }

    [Fact]
    public void Parse_single_OrderBy_remains_unchanged()
    {
        // regression: ThenBy 無しの単一 OrderBy は従来通り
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
    public void Parse_OrderBy_unknown_then_by_property_returns_null()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByStatusOrderByCreatedAtThenByUnknown",
            parameters: new[] { P("status") },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User",
            out var reason,
            out var _);

        Assert.Null(result);
        Assert.NotNull(reason);
    }

    [Fact]
    public void Parse_Top5ByStatusOrderByCreatedAtDescThenByName_combines_top_and_multikey()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "Top5ByStatusOrderByCreatedAtDescThenByName",
            parameters: new[] { P("status") },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE status = @status ORDER BY created_at DESC, name ASC LIMIT 5", result!.Value.Sql);
    }

    // ============================================================================
    // v3.2 PR#11 Part 2: Update verb (単一 SET column、 単一 Equal predicate)
    // ============================================================================

    [Fact]
    public void Parse_UpdateEmailById_emits_update_set_where()
    {
        // パラメータ順序: predicate (id) が先、 SET 値 (email) が後
        var result = MethodNameQueryParser.TryParse(
            methodName: "UpdateEmailById",
            parameters: new[]
            {
                new MethodNameQueryParser.MethodParam("id", "int"),
                new MethodNameQueryParser.MethodParam("email", "string"),
            },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.Equal("UPDATE users SET email = @email WHERE id = @id", result!.Value.Sql);
    }

    [Fact]
    public void Parse_UpdateStatusByEmail_emits_update_set_where_with_non_id_predicate()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "UpdateStatusByEmail",
            parameters: new[]
            {
                P("email"),
                P("status"),
            },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.Equal("UPDATE users SET status = @status WHERE email = @email", result!.Value.Sql);
    }

    [Fact]
    public void Parse_UpdateNameById_with_explicit_table_uses_table_name()
    {
        var entity = UserEntity(tableName: "app_users");
        var result = MethodNameQueryParser.TryParse(
            methodName: "UpdateNameById",
            parameters: new[]
            {
                new MethodNameQueryParser.MethodParam("id", "int"),
                new MethodNameQueryParser.MethodParam("name", "string"),
            },
            entity: entity,
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.Equal("UPDATE app_users SET name = @name WHERE id = @id", result!.Value.Sql);
    }

    [Fact]
    public void Parse_UpdateEmailById_emits_two_derived_parameters()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "UpdateEmailById",
            parameters: new[]
            {
                new MethodNameQueryParser.MethodParam("id", "int"),
                new MethodNameQueryParser.MethodParam("email", "string"),
            },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.Equal(2, result!.Value.Parameters.Length);
        // 順序は問わないが両方含まれていること
        var names = new HashSet<string>();
        foreach (var dp in result.Value.Parameters) names.Add(dp.ParamName);
        Assert.Contains("email", names);
        Assert.Contains("id", names);
    }

    [Fact]
    public void Parse_UpdateUnknownColumnById_returns_null_when_SET_prop_not_on_entity()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "UpdateUnknownColById",
            parameters: new[]
            {
                new MethodNameQueryParser.MethodParam("id", "int"),
                new MethodNameQueryParser.MethodParam("unknownCol", "string"),
            },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User",
            out var reason,
            out var _);

        Assert.Null(result);
        Assert.NotNull(reason);
    }

    [Fact]
    public void Parse_UpdateEmailByUnknownPred_returns_null_when_predicate_prop_not_on_entity()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "UpdateEmailByUnknownPred",
            parameters: new[]
            {
                new MethodNameQueryParser.MethodParam("unknownPred", "int"),
                new MethodNameQueryParser.MethodParam("email", "string"),
            },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User",
            out var reason,
            out var _);

        Assert.Null(result);
        Assert.NotNull(reason);
    }

    [Fact]
    public void Parse_UpdateEmailById_with_nullable_set_value_still_works()
    {
        // Email 列は nullable、 string? を SET 値として受ける。 derivation 側では NULL/non-null の区別を見ない。
        var result = MethodNameQueryParser.TryParse(
            methodName: "UpdateEmailById",
            parameters: new[]
            {
                new MethodNameQueryParser.MethodParam("id", "int"),
                new MethodNameQueryParser.MethodParam("email", "string?"),
            },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.Equal("UPDATE users SET email = @email WHERE id = @id", result!.Value.Sql);
    }

    // ============================================================================
    // v3.4: ~Async suffix strip-on-failure fallback
    //   C# 慣習通り FindByNameLikeAsync のような末尾 "Async" を Async-stripped 解釈で
    //   parse できるようにする (第 1 試行が失敗かつ末尾 "Async" かつ Async strip 後が verb 始まりの場合のみ)。
    //   IsAsync 等を持つ entity の Equal 述語との互換性 (= 第 1 試行成功なら strip しない) も担保する。
    // ============================================================================

    [Fact]
    public void Parse_FindByNameLikeAsync_strips_Async_suffix_and_parses_like()
    {
        // Red: 既存挙動では NLC013 "no predicates parsed"。 fallback 実装後は LIKE 述語として成功すること。
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByNameLikeAsync",
            parameters: new[] { P("name") },
            entity: ExtendedEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE name LIKE @name", result!.Value.Sql);
    }

    [Fact]
    public void Parse_FindByIdAsync_strips_Async_suffix_for_simple_equal()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByIdAsync",
            parameters: new[] { new MethodNameQueryParser.MethodParam("id", "int") },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE id = @id", result!.Value.Sql);
    }

    [Fact]
    public void Parse_FindByStatusOrderByIdAsync_strips_Async_then_handles_orderby()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByStatusOrderByIdAsync",
            parameters: new[] { P("status") },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE status = @status ORDER BY id ASC", result!.Value.Sql);
    }

    [Fact]
    public void Parse_FindByAgeBetweenAsync_strips_Async_for_between()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByAgeBetweenAsync",
            parameters: new[]
            {
                new MethodNameQueryParser.MethodParam("low", "int"),
                new MethodNameQueryParser.MethodParam("high", "int"),
            },
            entity: ExtendedEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE age BETWEEN @low AND @high", result!.Value.Sql);
    }

    [Fact]
    public void Parse_FindByNameStartsWithAsync_strips_Async_for_wrap_predicate()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByNameStartsWithAsync",
            parameters: new[] { P("name") },
            entity: ExtendedEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE name LIKE @wrapNameStartsWith ESCAPE '!'", result!.Value.Sql);
        Assert.Single(result!.Value.WrapParameters);
    }

    [Fact]
    public void Parse_FindByStatusInAsync_strips_Async_for_in_predicate()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByStatusInAsync",
            parameters: new[] { new MethodNameQueryParser.MethodParam("status", "System.Collections.Generic.IEnumerable<string>") },
            entity: ExtendedEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE status IN (@status)", result!.Value.Sql);
    }

    [Fact]
    public void Parse_CountByStatusAsync_strips_Async_for_count_verb()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "CountByStatusAsync",
            parameters: new[] { P("status") },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.Equal("SELECT COUNT(*) FROM users WHERE status = @status", result!.Value.Sql);
    }

    [Fact]
    public void Parse_DeleteByIdAsync_strips_Async_for_delete_verb()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "DeleteByIdAsync",
            parameters: new[] { new MethodNameQueryParser.MethodParam("id", "int") },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.Equal("DELETE FROM users WHERE id = @id", result!.Value.Sql);
    }

    [Fact]
    public void Parse_UpdateStatusByIdAsync_strips_Async_for_update_verb()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "UpdateStatusByIdAsync",
            parameters: new[]
            {
                new MethodNameQueryParser.MethodParam("id", "int"),
                P("status"),
            },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.Equal("UPDATE users SET status = @status WHERE id = @id", result!.Value.Sql);
    }

    [Fact]
    public void Parse_FindAllAsync_strips_Async_for_findall()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindAllAsync",
            parameters: System.Array.Empty<MethodNameQueryParser.MethodParam>(),
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.Equal("SELECT id, name, email, status, category, created_at FROM users", result!.Value.Sql);
    }

    [Fact]
    public void Parse_Top5ByStatusAsync_strips_Async_for_top()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "Top5ByStatusAsync",
            parameters: new[] { P("status") },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE status = @status LIMIT 5", result!.Value.Sql);
    }

    [Fact]
    public void Parse_FirstByEmailAsync_strips_Async_for_first()
    {
        var result = MethodNameQueryParser.TryParse(
            methodName: "FirstByEmailAsync",
            parameters: new[] { P("email") },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User");

        Assert.NotNull(result);
        Assert.EndsWith("WHERE email = @email LIMIT 1", result!.Value.Sql);
    }

    [Fact]
    public void Parse_FindByIsAsync_with_IsAsync_column_does_not_strip_Async()
    {
        // エッジケース: entity が "IsAsync" 列を持つ → 第 1 試行 (FindByIsAsync) が成功すべき。
        // strip 後の "FindByIs" は entity に "Is" 列がないため第 2 試行不要。
        var cols = new[]
        {
            new EntityColumnBinding("id", "Id", "int", IsNullable: false),
            new EntityColumnBinding("is_async", "IsAsync", "bool", IsNullable: false),
        };
        var entity = new EntityShapeModel(
            TypeFullName: "Sample.Job",
            ConstructionMode: EntityConstructionMode.PositionalRecord,
            Columns: new EquatableArray<EntityColumnBinding>(cols),
            TableName: "jobs");

        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByIsAsync",
            parameters: new[] { new MethodNameQueryParser.MethodParam("isAsync", "bool") },
            entity: entity,
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "Job");

        Assert.NotNull(result);
        // 第 1 試行 (Async strip 無し) で IsAsync 列の Equal 述語として成功すること
        Assert.EndsWith("WHERE is_async = @isAsync", result!.Value.Sql);
    }

    [Fact]
    public void Parse_FindAsync_alone_returns_null_with_NLC013_reason()
    {
        // 第 1 試行 (FindAsync) → "Async" の後に "By" が無く derivation 失敗。
        // 第 2 試行 (Find のみ) → "By" も "All" も無く derivation 失敗 → NLC013 stub fallback。
        // hasRecognizedVerb は true で返り、 caller (QueryDerivationParser) が stub を emit する。
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindAsync",
            parameters: System.Array.Empty<MethodNameQueryParser.MethodParam>(),
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User",
            out var reason,
            out var hasRecognizedVerb);

        Assert.Null(result);
        Assert.True(hasRecognizedVerb);
        Assert.NotNull(reason);
    }

    [Fact]
    public void Parse_FindByAsync_returns_null_with_NLC013_reason()
    {
        // 第 1 試行: "FindByAsync" → "Async" property を entity に求めるが無し → 失敗
        // 第 2 試行: "FindBy" → "By" の後に predicate prop が無い → 失敗
        // → 両方失敗 → null + reason set
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByAsync",
            parameters: System.Array.Empty<MethodNameQueryParser.MethodParam>(),
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User",
            out var reason,
            out var hasRecognizedVerb);

        Assert.Null(result);
        Assert.True(hasRecognizedVerb);
        Assert.NotNull(reason);
    }

    [Fact]
    public void Parse_lowercase_async_suffix_is_not_stripped()
    {
        // C# 慣習に合わせ、 ~async (小文字) は剥がさない。
        // "FindByNameLikeasync" → "Likeasync" として解釈、 trie の Like keyword 後に "async" が
        // 大文字始まりでないため operator として認識されず、 propName 末尾が解決できず失敗。
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByNameLikeasync",
            parameters: new[] { P("name") },
            entity: ExtendedEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User",
            out var reason,
            out var _);

        Assert.Null(result);
        Assert.NotNull(reason);
    }

    [Fact]
    public void Parse_DoSomethingAsync_returns_null_when_verb_unrecognized()
    {
        // "Async" suffix だけでは verb 認識のトリガーにならない (= verb で始まらない random Async 終わり method を誤認しない)
        var result = MethodNameQueryParser.TryParse(
            methodName: "DoSomethingAsync",
            parameters: new[] { P("email") },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User",
            out var _,
            out var hasRecognizedVerb);

        Assert.Null(result);
        Assert.False(hasRecognizedVerb);
    }

    // ThenBy がプロパティ名の途中で誤認しないこと: "Notification" prefix の "Not" と同様、
    // entity プロパティ名に "ThenBy..." が含まれていても誤分離は起きないこと (FindAll で Find が動詞、
    // entity の "All" は存在しない → derivation 失敗、 でも安全)。
    // ここでは ThenBy をプロパティ名扱いしない (= OrderBy 後でしか有効) という挙動を担保する。
    [Fact]
    public void Parse_ThenBy_in_predicate_position_does_not_trigger_multikey()
    {
        // "FindByStatusThenByName" → ThenBy は connector ではないため、 SplitPredicates は
        // "StatusThenByName" を properly split できず、 derivation 失敗 (NLC013 stub fallback) する想定。
        var result = MethodNameQueryParser.TryParse(
            methodName: "FindByStatusThenByName",
            parameters: new[] { P("status"), P("name") },
            entity: UserEntity(),
            namingKind: NamingConventionKind.SnakeCase,
            dialect: DefaultDialect.Instance,
            entityClassName: "User",
            out var _,
            out var _);

        // 重要: multi-key OrderBy として解釈してはいけない
        // SQL に "ORDER BY" が出ないこと
        if (result is not null)
        {
            Assert.DoesNotContain(" ORDER BY ", result.Value.Sql);
        }
    }
}
