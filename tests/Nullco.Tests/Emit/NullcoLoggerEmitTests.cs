using Microsoft.CodeAnalysis;

namespace Nullco.Tests.Emit;

/// <summary>
/// v3.3 PR#17 H-11: <c>[NullcoLogger]</c> opt-in attribute での LoggerMessage / partial method emit テスト。
/// attribute が無い (default) と log emit 一切無し、 attribute が付いた field/property がある場合だけ
/// per-method partial method 宣言と finally 内の呼び出しが emit される。
/// </summary>
public class NullcoLoggerEmitTests : GeneratorTestBase
{
    private const string RepoWithoutLogger = """
        using System.Data.Common;
        using Nullco;

        namespace Sample;

        public partial class UserRepository
        {
            private DbConnection _connection = null!;

            [NullcoQuery("SELECT COUNT(*) FROM users")]
            public partial int Count();
        }
        """;

    private const string RepoWithLoggerField = """
        using System.Data.Common;
        using Microsoft.Extensions.Logging;
        using Nullco;

        namespace Sample;

        public partial class UserRepository
        {
            private DbConnection _connection = null!;
            [NullcoLogger]
            private readonly ILogger _logger = null!;

            [NullcoQuery("SELECT COUNT(*) FROM users")]
            public partial int Count();

            [NullcoQuery("DELETE FROM users WHERE id = @id")]
            public partial int Delete(int id);
        }
        """;

    private const string RepoWithGenericLoggerProperty = """
        using System.Data.Common;
        using Microsoft.Extensions.Logging;
        using Nullco;

        namespace Sample;

        public partial class UserRepository
        {
            private DbConnection _connection = null!;
            [NullcoLogger]
            public ILogger<UserRepository> Logger { get; } = null!;

            [NullcoQuery("SELECT COUNT(*) FROM users")]
            public partial int Count();
        }
        """;

    [Fact]
    public void Without_NullcoLogger_attribute_no_logger_emit_happens()
    {
        var (driver, _) = RunGeneratorWithDiagnostics(RepoWithoutLogger);

        var text = driver.GeneratedTrees
            .First(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"))
            .ToString();

        Assert.DoesNotContain("LoggerMessage", text);
        Assert.DoesNotContain("__NullcoLog_", text);
        Assert.DoesNotContain("Microsoft.Extensions.Logging", text);
    }

    [Fact]
    public void With_NullcoLogger_field_partial_method_declared_per_method()
    {
        var (driver, _) = RunGeneratorWithDiagnostics(RepoWithLoggerField);

        var text = driver.GeneratedTrees
            .First(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"))
            .ToString();

        Assert.Contains("[global::Microsoft.Extensions.Logging.LoggerMessage(EventId = 1", text);
        Assert.Contains("__NullcoLog_Count(global::Microsoft.Extensions.Logging.ILogger logger", text);
        Assert.Contains("[global::Microsoft.Extensions.Logging.LoggerMessage(EventId = 2", text);
        Assert.Contains("__NullcoLog_Delete(global::Microsoft.Extensions.Logging.ILogger logger", text);
    }

    [Fact]
    public void With_NullcoLogger_field_call_site_emitted_in_finally()
    {
        var (driver, _) = RunGeneratorWithDiagnostics(RepoWithLoggerField);

        var text = driver.GeneratedTrees
            .First(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"))
            .ToString();

        Assert.Contains("__NullcoLog_Count(_logger, \"UserRepository\", \"Count\", __nullcoElapsed);", text);
    }

    [Fact]
    public void With_NullcoLogger_generic_property_logger_field_detected()
    {
        var (driver, _) = RunGeneratorWithDiagnostics(RepoWithGenericLoggerProperty);

        var text = driver.GeneratedTrees
            .First(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"))
            .ToString();

        Assert.Contains("__NullcoLog_Count(Logger,", text);
    }

    [Fact]
    public void With_NullcoLogger_field_user_compilation_has_no_CS_errors_in_generated_source()
    {
        var (driver, diags) = RunGeneratorWithDiagnostics(RepoWithLoggerField);

        // 生成された g.cs 自体が C# として valid であることを確認する。 LoggerMessage source-gen は
        // user 側の compile step で別 generator が走る前提 (本テスト harness では runner として登録されていないため
        // partial method の impl は未提供 = CS8795 が出る) なので、 partial method の impl 未提供 (CS8795) 以外の
        // 真にやばい CS error が無いことを assert する。
        var realErrors = diags.Where(d =>
            d.Severity == DiagnosticSeverity.Error
            && d.Id.StartsWith("CS")
            && d.Id != "CS8795" // partial method impl 未提供 — LoggerMessage gen 不在の harness では出る
        ).ToList();
        Assert.True(realErrors.Count == 0, "Unexpected CS errors: " + string.Join(" | ", realErrors.Select(e => e.Id + ":" + e.GetMessage())));
    }

    [Fact]
    public void EmitObservability_false_omits_logger_emit_even_when_attribute_present()
    {
        var props = new Dictionary<string, string>
        {
            ["build_property.NullcoEmitObservability"] = "false",
        };
        var (driver, _) = RunGeneratorWithDiagnostics(RepoWithLoggerField, props);

        var text = driver.GeneratedTrees
            .First(t => t.FilePath.EndsWith("Sample.UserRepository.g.cs"))
            .ToString();

        Assert.DoesNotContain("__NullcoLog_", text);
        Assert.DoesNotContain("LoggerMessage", text);
    }
}
