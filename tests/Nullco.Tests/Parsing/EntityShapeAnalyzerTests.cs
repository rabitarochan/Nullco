using Basic.Reference.Assemblies;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Nullco.Models;
using Nullco.Parsing;

namespace Nullco.Tests.Parsing;

public class EntityShapeAnalyzerTests
{
    private static (ITypeSymbol Type, Compilation Compilation) GetType(string source, string typeMetadataName)
    {
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = CSharpCompilation.Create(
            assemblyName: "EntityShapeAnalyzerTests.Dynamic",
            syntaxTrees: new[] { tree },
            references: Net80.References.All,
            options: new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));

        var type = compilation.GetTypeByMetadataName(typeMetadataName)
            ?? throw new InvalidOperationException($"Type {typeMetadataName} not found.");
        return (type, compilation);
    }

    [Fact]
    public void Positional_record_yields_PositionalRecord_mode_with_parameter_columns()
    {
        var source = """
            namespace Sample;
            public record User(int Id, string Name);
            """;
        var (type, comp) = GetType(source, "Sample.User");

        var shape = EntityShapeAnalyzer.Analyze(type, comp);

        Assert.Equal("Sample.User", shape.TypeFullName);
        Assert.Equal(EntityConstructionMode.PositionalRecord, shape.ConstructionMode);
        Assert.Equal(2, shape.Columns.Length);
        Assert.Equal("id", shape.Columns[0].ColumnName);
        Assert.Equal("Id", shape.Columns[0].MemberName);
        Assert.Equal("int", shape.Columns[0].MemberTypeFullName);
        Assert.False(shape.Columns[0].IsNullable);
        Assert.Equal("name", shape.Columns[1].ColumnName);
        Assert.Equal("Name", shape.Columns[1].MemberName);
        Assert.Equal("string", shape.Columns[1].MemberTypeFullName);
    }

    [Fact]
    public void Class_with_init_properties_yields_InitProperties_mode()
    {
        var source = """
            namespace Sample;
            public class User
            {
                public int Id { get; init; }
                public string Name { get; init; } = "";
            }
            """;
        var (type, comp) = GetType(source, "Sample.User");

        var shape = EntityShapeAnalyzer.Analyze(type, comp);

        Assert.Equal(EntityConstructionMode.InitProperties, shape.ConstructionMode);
        Assert.Equal(2, shape.Columns.Length);
        Assert.Equal("id", shape.Columns[0].ColumnName);
        Assert.Equal("name", shape.Columns[1].ColumnName);
    }

    [Fact]
    public void Class_with_settable_properties_yields_InitProperties_mode()
    {
        var source = """
            namespace Sample;
            public class User
            {
                public int Id { get; set; }
                public string Name { get; set; } = "";
            }
            """;
        var (type, comp) = GetType(source, "Sample.User");

        var shape = EntityShapeAnalyzer.Analyze(type, comp);

        Assert.Equal(EntityConstructionMode.InitProperties, shape.ConstructionMode);
        Assert.Equal(2, shape.Columns.Length);
    }

    [Fact]
    public void Class_with_ctor_then_extra_property_yields_CtorAndProps_mode()
    {
        var source = """
            namespace Sample;
            public class User
            {
                public User(int id, string name) { Id = id; Name = name; }
                public int Id { get; }
                public string Name { get; }
                public string? Email { get; set; }
            }
            """;
        var (type, comp) = GetType(source, "Sample.User");

        var shape = EntityShapeAnalyzer.Analyze(type, comp);

        Assert.Equal(EntityConstructionMode.CtorAndProps, shape.ConstructionMode);
        Assert.Equal(3, shape.Columns.Length);
        Assert.Equal("id", shape.Columns[0].ColumnName);
        Assert.Equal("name", shape.Columns[1].ColumnName);
        Assert.Equal("email", shape.Columns[2].ColumnName);
        Assert.True(shape.Columns[2].IsNullable);
    }

    [Fact]
    public void Pascal_property_name_is_mapped_to_snake_case_column()
    {
        var source = """
            namespace Sample;
            public class User
            {
                public int Id { get; init; }
                public string UserName { get; init; } = "";
                public System.DateTime CreatedAt { get; init; }
            }
            """;
        var (type, comp) = GetType(source, "Sample.User");

        var shape = EntityShapeAnalyzer.Analyze(type, comp);

        Assert.Equal("id", shape.Columns[0].ColumnName);
        Assert.Equal("user_name", shape.Columns[1].ColumnName);
        Assert.Equal("created_at", shape.Columns[2].ColumnName);
    }

    [Fact]
    public void Nullable_reference_property_marks_IsNullable_true()
    {
        var source = """
            namespace Sample;
            public class User
            {
                public int Id { get; init; }
                public string? Email { get; init; }
            }
            """;
        var (type, comp) = GetType(source, "Sample.User");

        var shape = EntityShapeAnalyzer.Analyze(type, comp);

        Assert.False(shape.Columns[0].IsNullable);
        Assert.True(shape.Columns[1].IsNullable);
    }

    [Fact]
    public void TypeFullName_does_not_include_global_prefix()
    {
        var source = """
            namespace Sample.Nested;
            public class User { public int Id { get; init; } }
            """;
        var (type, comp) = GetType(source, "Sample.Nested.User");

        var shape = EntityShapeAnalyzer.Analyze(type, comp);

        Assert.Equal("Sample.Nested.User", shape.TypeFullName);
        Assert.DoesNotContain("global::", shape.TypeFullName);
    }

    [Fact]
    public void NullcoColumn_attribute_on_init_property_overrides_convention_column_name()
    {
        var source = """
            namespace Nullco
            {
                [global::System.AttributeUsage(global::System.AttributeTargets.Property | global::System.AttributeTargets.Field)]
                internal sealed class NullcoColumnAttribute : global::System.Attribute
                {
                    public NullcoColumnAttribute(string name) { Name = name; }
                    public string Name { get; }
                }
            }
            namespace Sample
            {
                public class User
                {
                    public int Id { get; init; }
                    [global::Nullco.NullcoColumn("user_email")]
                    public string? Email { get; init; }
                }
            }
            """;
        var (type, comp) = GetType(source, "Sample.User");

        var shape = EntityShapeAnalyzer.Analyze(type, comp);

        Assert.Equal(2, shape.Columns.Length);
        Assert.Equal("id", shape.Columns[0].ColumnName);
        Assert.Equal("user_email", shape.Columns[1].ColumnName);
        Assert.Equal("Email", shape.Columns[1].MemberName);
    }

    [Fact]
    public void NullcoColumn_attribute_on_positional_record_parameter_overrides_convention()
    {
        var source = """
            namespace Nullco
            {
                [global::System.AttributeUsage(global::System.AttributeTargets.Property | global::System.AttributeTargets.Field)]
                internal sealed class NullcoColumnAttribute : global::System.Attribute
                {
                    public NullcoColumnAttribute(string name) { Name = name; }
                    public string Name { get; }
                }
            }
            namespace Sample
            {
                public record User(int Id, [property: global::Nullco.NullcoColumn("user_name")] string Name);
            }
            """;
        var (type, comp) = GetType(source, "Sample.User");

        var shape = EntityShapeAnalyzer.Analyze(type, comp);

        Assert.Equal(EntityConstructionMode.PositionalRecord, shape.ConstructionMode);
        Assert.Equal("id", shape.Columns[0].ColumnName);
        Assert.Equal("user_name", shape.Columns[1].ColumnName);
    }

    [Fact]
    public void NullcoTable_attribute_on_entity_class_is_captured_in_TableName()
    {
        var source = """
            namespace Nullco
            {
                [global::System.AttributeUsage(global::System.AttributeTargets.Class | global::System.AttributeTargets.Struct)]
                internal sealed class NullcoTableAttribute : global::System.Attribute
                {
                    public NullcoTableAttribute(string name) { Name = name; }
                    public string Name { get; }
                }
            }
            namespace Sample
            {
                [global::Nullco.NullcoTable("app_users")]
                public class User { public int Id { get; init; } }
            }
            """;
        var (type, comp) = GetType(source, "Sample.User");

        var shape = EntityShapeAnalyzer.Analyze(type, comp);

        Assert.Equal("app_users", shape.TableName);
    }

    [Fact]
    public void Entity_without_NullcoTable_has_null_TableName()
    {
        var source = """
            namespace Sample;
            public class User { public int Id { get; init; } }
            """;
        var (type, comp) = GetType(source, "Sample.User");

        var shape = EntityShapeAnalyzer.Analyze(type, comp);

        Assert.Null(shape.TableName);
    }

    [Fact]
    public void NullcoTable_attribute_on_positional_record_is_captured_in_TableName()
    {
        var source = """
            namespace Nullco
            {
                [global::System.AttributeUsage(global::System.AttributeTargets.Class | global::System.AttributeTargets.Struct)]
                internal sealed class NullcoTableAttribute : global::System.Attribute
                {
                    public NullcoTableAttribute(string name) { Name = name; }
                    public string Name { get; }
                }
            }
            namespace Sample
            {
                [global::Nullco.NullcoTable("app_users")]
                public record User(int Id, string Name);
            }
            """;
        var (type, comp) = GetType(source, "Sample.User");

        var shape = EntityShapeAnalyzer.Analyze(type, comp);

        Assert.Equal(EntityConstructionMode.PositionalRecord, shape.ConstructionMode);
        Assert.Equal("app_users", shape.TableName);
    }

    [Fact]
    public void NullcoTable_attribute_on_ctor_props_class_is_captured_in_TableName()
    {
        var source = """
            namespace Nullco
            {
                [global::System.AttributeUsage(global::System.AttributeTargets.Class | global::System.AttributeTargets.Struct)]
                internal sealed class NullcoTableAttribute : global::System.Attribute
                {
                    public NullcoTableAttribute(string name) { Name = name; }
                    public string Name { get; }
                }
            }
            namespace Sample
            {
                [global::Nullco.NullcoTable("app_users")]
                public class User
                {
                    public User(int id, string name) { Id = id; Name = name; }
                    public int Id { get; }
                    public string Name { get; }
                }
            }
            """;
        var (type, comp) = GetType(source, "Sample.User");

        var shape = EntityShapeAnalyzer.Analyze(type, comp);

        Assert.Equal(EntityConstructionMode.CtorAndProps, shape.ConstructionMode);
        Assert.Equal("app_users", shape.TableName);
    }

    [Fact]
    public void NullcoTable_attribute_without_constructor_argument_yields_null_TableName()
    {
        // 現状仕様: TryGetExplicitTableName は ConstructorArguments.Length > 0 を要求するため、
        // 引数なしコンストラクタを持つ NullcoTable 同名属性を付けても TableName は null になる。
        // (実物の NullcoTableAttribute には引数なし ctor が無いので、ユーザが偶発的に同名 attribute を
        // 別 ctor で定義したケースを想定して挙動を lock-in する。)
        var source = """
            namespace Nullco
            {
                [global::System.AttributeUsage(global::System.AttributeTargets.Class | global::System.AttributeTargets.Struct)]
                internal sealed class NullcoTableAttribute : global::System.Attribute
                {
                    public NullcoTableAttribute() { }
                }
            }
            namespace Sample
            {
                [global::Nullco.NullcoTable]
                public class User { public int Id { get; init; } }
            }
            """;
        var (type, comp) = GetType(source, "Sample.User");

        var shape = EntityShapeAnalyzer.Analyze(type, comp);

        Assert.Null(shape.TableName);
    }

    [Fact]
    public void NullcoTable_attribute_with_empty_string_argument_yields_null_TableName()
    {
        // 現状仕様: 空文字列は !string.IsNullOrEmpty チェックで弾かれ null になる。
        var source = """
            namespace Nullco
            {
                [global::System.AttributeUsage(global::System.AttributeTargets.Class | global::System.AttributeTargets.Struct)]
                internal sealed class NullcoTableAttribute : global::System.Attribute
                {
                    public NullcoTableAttribute(string name) { Name = name; }
                    public string Name { get; }
                }
            }
            namespace Sample
            {
                [global::Nullco.NullcoTable("")]
                public class User { public int Id { get; init; } }
            }
            """;
        var (type, comp) = GetType(source, "Sample.User");

        var shape = EntityShapeAnalyzer.Analyze(type, comp);

        Assert.Null(shape.TableName);
    }

    [Fact]
    public void NullcoTable_attribute_preserves_case_when_explicit()
    {
        // 現状仕様: 明示名は snake_case 変換などを一切行わず原文を保持する。
        var source = """
            namespace Nullco
            {
                [global::System.AttributeUsage(global::System.AttributeTargets.Class | global::System.AttributeTargets.Struct)]
                internal sealed class NullcoTableAttribute : global::System.Attribute
                {
                    public NullcoTableAttribute(string name) { Name = name; }
                    public string Name { get; }
                }
            }
            namespace Sample
            {
                [global::Nullco.NullcoTable("UserAccount")]
                public class User { public int Id { get; init; } }
            }
            """;
        var (type, comp) = GetType(source, "Sample.User");

        var shape = EntityShapeAnalyzer.Analyze(type, comp);

        Assert.Equal("UserAccount", shape.TableName);
    }

    [Fact]
    public void NullcoTable_attribute_on_struct_entity_is_captured_in_TableName()
    {
        // AttributeUsage は Class | Struct を許容しているため struct でも有効。
        var source = """
            namespace Nullco
            {
                [global::System.AttributeUsage(global::System.AttributeTargets.Class | global::System.AttributeTargets.Struct)]
                internal sealed class NullcoTableAttribute : global::System.Attribute
                {
                    public NullcoTableAttribute(string name) { Name = name; }
                    public string Name { get; }
                }
            }
            namespace Sample
            {
                [global::Nullco.NullcoTable("user_struct")]
                public struct User
                {
                    public int Id { get; init; }
                }
            }
            """;
        var (type, comp) = GetType(source, "Sample.User");

        var shape = EntityShapeAnalyzer.Analyze(type, comp);

        Assert.Equal("user_struct", shape.TableName);
    }

    [Fact]
    public void Enum_property_marks_IsEnum_true()
    {
        var source = """
            namespace Sample;
            public enum Status { Active = 1, Inactive = 2 }
            public class User
            {
                public int Id { get; init; }
                public Status Status { get; init; }
            }
            """;
        var (type, comp) = GetType(source, "Sample.User");

        var shape = EntityShapeAnalyzer.Analyze(type, comp);

        Assert.False(shape.Columns[0].IsEnum);
        Assert.True(shape.Columns[1].IsEnum);
        Assert.Equal("Sample.Status", shape.Columns[1].MemberTypeFullName);
    }

    [Fact]
    public void Enum_property_on_positional_record_marks_IsEnum_true()
    {
        var source = """
            namespace Sample;
            public enum Status { Active = 1, Inactive = 2 }
            public record User(int Id, Status Status);
            """;
        var (type, comp) = GetType(source, "Sample.User");

        var shape = EntityShapeAnalyzer.Analyze(type, comp);

        Assert.False(shape.Columns[0].IsEnum);
        Assert.True(shape.Columns[1].IsEnum);
    }

    [Fact]
    public void Nullable_enum_property_marks_IsEnum_true_and_IsNullable_true()
    {
        var source = """
            namespace Sample;
            public enum Status { Active = 1, Inactive = 2 }
            public class User
            {
                public int Id { get; init; }
                public Status? Status { get; init; }
            }
            """;
        var (type, comp) = GetType(source, "Sample.User");

        var shape = EntityShapeAnalyzer.Analyze(type, comp);

        Assert.True(shape.Columns[1].IsEnum);
        Assert.True(shape.Columns[1].IsNullable);
        Assert.Equal("Sample.Status", shape.Columns[1].MemberTypeFullName);
    }

    [Fact]
    public void NullcoColumn_attribute_on_ctor_props_property_overrides_convention()
    {
        var source = """
            namespace Nullco
            {
                [global::System.AttributeUsage(global::System.AttributeTargets.Property | global::System.AttributeTargets.Field)]
                internal sealed class NullcoColumnAttribute : global::System.Attribute
                {
                    public NullcoColumnAttribute(string name) { Name = name; }
                    public string Name { get; }
                }
            }
            namespace Sample
            {
                public class User
                {
                    public User(int id, string name) { Id = id; Name = name; }
                    public int Id { get; }
                    [global::Nullco.NullcoColumn("display_name")]
                    public string Name { get; }
                }
            }
            """;
        var (type, comp) = GetType(source, "Sample.User");

        var shape = EntityShapeAnalyzer.Analyze(type, comp);

        Assert.Equal(EntityConstructionMode.CtorAndProps, shape.ConstructionMode);
        Assert.Equal("id", shape.Columns[0].ColumnName);
        Assert.Equal("display_name", shape.Columns[1].ColumnName);
    }
}
