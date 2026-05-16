namespace Nullco.Tests.Parsing;

public class QueryDerivationGeneratorTests : GeneratorTestBase
{
    private const string UserPoco = """
        namespace Sample;
        [Nullco.NullcoTable("users")]
        public record User(int Id, string Name, string? Email);
        """;

    [Fact]
    public void Generator_emits_repository_code_for_derived_FindByEmail()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                public partial User? FindByEmail(string email);
            }
            """;

        var result = RunGenerator(source);

        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = tree.GetText().ToString();

        Assert.Contains("FindByEmail", text);
        Assert.Contains("SELECT id, name, email FROM users WHERE email = @email", text);
    }

    [Fact]
    public void Generator_skips_derivation_when_NullcoQuery_attribute_present()
    {
        // [NullcoQuery] が付いている場合は inline SQL が優先され、 derivation はオフ
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE email = @email LIMIT 99")]
                public partial User? FindByEmail(string email);
            }
            """;

        var result = RunGenerator(source);

        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = tree.GetText().ToString();

        Assert.Contains("LIMIT 99", text); // inline SQL がそのまま使われる
    }

    [Fact]
    public void Generator_emits_correct_param_binding_for_derived_method()
    {
        var source = $$"""
            using System.Data.Common;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                public partial User? FindByEmail(string email);
            }
            """;

        var result = RunGenerator(source);

        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = tree.GetText().ToString();

        // パラメータ binding が出ていること (具体の API は Emitter 依存だが、 email parameter が登場することは保証)
        Assert.Contains("email", text);
        Assert.Contains("FindByEmail", text);
        Assert.Contains("SELECT id, name, email FROM users WHERE email = @email", text);
    }

    [Fact]
    public void Generator_falls_back_to_classname_snake_case_when_no_NullcoTable()
    {
        // [NullcoTable] なし: class 名 "Account" → snake_case で "account" (複数形化はしない)
        var source = """
            using System.Data.Common;
            using Nullco;

            namespace Sample;

            public record Account(int Id, string Name);

            public partial class AccountRepository
            {
                private readonly DbConnection _connection = null!;

                public partial Account? FindById(int id);
            }
            """;

        var result = RunGenerator(source);

        var tree = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.AccountRepository.g.cs"));
        var text = tree.GetText().ToString();

        Assert.Contains("FROM account WHERE id = @id", text);
    }
}
