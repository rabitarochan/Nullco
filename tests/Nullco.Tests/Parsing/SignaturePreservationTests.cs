namespace Nullco.Tests.Parsing;

public class SignaturePreservationTests : GeneratorTestBase
{
    private const string UserPoco = """
        namespace Sample;
        public record User(int Id, string Name, string? Email);
        """;

    [Fact]
    public void Generated_signature_matches_user_declaration_when_CT_is_first()
    {
        var source = $$"""
            using System.Data.Common;
            using System.Threading;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public partial User? Get(CancellationToken ct, int id);
            }
            """;

        var (_, diagnostics) = RunGeneratorWithDiagnostics(source);

        var errors = diagnostics
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error && d.Id.StartsWith("CS"))
            .Select(d => d.Id + ": " + d.GetMessage())
            .ToList();
        Assert.True(errors.Count == 0, "Expected no CS errors but found: " + string.Join(" | ", errors));
    }

    [Fact]
    public void EnumeratorCancellation_is_not_duplicated_when_user_pre_annotated()
    {
        var source = $$"""
            using System.Collections.Generic;
            using System.Data.Common;
            using System.Runtime.CompilerServices;
            using System.Threading;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users")]
                public partial IAsyncEnumerable<User> Stream([EnumeratorCancellation] CancellationToken ct = default);
            }
            """;

        var (_, diagnostics) = RunGeneratorWithDiagnostics(source);

        var errors = diagnostics
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error && d.Id.StartsWith("CS"))
            .Select(d => d.Id + ": " + d.GetMessage())
            .ToList();
        Assert.True(errors.Count == 0, "Expected no CS errors but found: " + string.Join(" | ", errors));
    }

    [Fact]
    public void Tx_in_middle_position_keeps_user_declared_order()
    {
        var source = $$"""
            using System.Data.Common;
            using System.Threading;
            using System.Threading.Tasks;
            using Nullco;

            {{UserPoco}}

            public partial class UserRepository
            {
                private readonly DbConnection _connection = null!;

                [NullcoQuery("SELECT id, name, email FROM users WHERE id = @id")]
                public partial Task<User?> FindAsync(int id, DbTransaction? tx, CancellationToken ct);
            }
            """;

        var (driver, diagnostics) = RunGeneratorWithDiagnostics(source);

        var errors = diagnostics
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error && d.Id.StartsWith("CS"))
            .Select(d => d.Id + ": " + d.GetMessage())
            .ToList();
        Assert.True(errors.Count == 0, "Expected no CS errors but found: " + string.Join(" | ", errors));

        var tree = driver.GeneratedTrees.Single(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"));
        var text = tree.GetText().ToString();
        Assert.Contains("FindAsync(int id, global::System.Data.Common.DbTransaction? tx, global::System.Threading.CancellationToken ct)", text);
    }
}
