// v3.0 H-13: Nullco.Abstractions に同梱される polyfill 群を検証するテスト。
// internal shim は InternalsVisibleTo("Nullco.Tests") 経由で参照可能。
// net8.0 (BCL に DateOnly / TimeOnly / NullableAttributes 既存) でテストを走らせるため、
// shim 型は完全修飾 (Nullco.Abstractions.Polyfills.*) で参照し ambiguous を避ける。

using System.Reflection;
using Nullco.Abstractions;

namespace Nullco.Tests.Polyfills;

public class AbstractionsPolyfillTests
{
    private static Assembly AbstractionsAssembly => typeof(Page<>).Assembly;

    // ---------- Cycle 1: Nullco.Abstractions の TFM / csproj 設定が想定通り ----------

    [Fact]
    public void Abstractions_TargetsNetstandard20()
    {
        // E 章: Nullco.Abstractions は netstandard2.0 single-target 維持。
        // 実行ホストが net8.0 でも、 物理アセンブリの TargetFramework attribute を見れば検証可能。
        var tfm = AbstractionsAssembly
            .GetCustomAttribute<System.Runtime.Versioning.TargetFrameworkAttribute>();

        Assert.NotNull(tfm);
        Assert.Contains(".NETStandard,Version=v2.0", tfm!.FrameworkName);
    }

    [Theory]
    [InlineData("Microsoft.Bcl.AsyncInterfaces", "8.0.0")]
    [InlineData("System.Memory", "4.5.5")]
    [InlineData("System.Threading.Tasks.Extensions", "4.5.4")]
    public void Abstractions_Csproj_DeclaresPolyfillPackageReference(string packageId, string version)
    {
        // E 章: H-13 polyfill の NuGet 依存は Microsoft 公式 3 個に限定。
        // .NET 標準ライブラリへ統合されている net8.0 ホストでは reflection で参照を観測できないため、
        // csproj の PackageReference を直接検証する。
        var csprojPath = LocateAbstractionsCsproj();
        var xml = System.IO.File.ReadAllText(csprojPath);

        var pattern = $"<PackageReference Include=\"{packageId}\" Version=\"{version}\"";
        Assert.Contains(pattern, xml);
    }

    private static string LocateAbstractionsCsproj()
    {
        // テスト実行時の bin/Debug/net8.0 から repo root に上がって参照する。
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = System.IO.Path.Combine(
                dir.FullName, "src", "Nullco.Abstractions", "Nullco.Abstractions.csproj");
            if (System.IO.File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new System.IO.FileNotFoundException("Nullco.Abstractions.csproj が見つからない");
    }

    // ---------- Cycle 2: 自前 shim が internal で存在する ----------

    [Fact]
    public void IsExternalInit_ExistsAsInternalInAbstractions()
    {
        // PR#3 で先行追加済 (回帰防止)。
        var type = AbstractionsAssembly.GetType(
            "System.Runtime.CompilerServices.IsExternalInit",
            throwOnError: false);

        Assert.NotNull(type);
        Assert.False(type!.IsPublic, "IsExternalInit shim must be internal");
    }

    [Fact]
    public void NullableAttributes_DefinedInAbstractions()
    {
        // System.Diagnostics.CodeAnalysis namespace に internal 定義されているはず。
        string[] expected =
        [
            "System.Diagnostics.CodeAnalysis.MaybeNullWhenAttribute",
            "System.Diagnostics.CodeAnalysis.NotNullWhenAttribute",
            "System.Diagnostics.CodeAnalysis.AllowNullAttribute",
            "System.Diagnostics.CodeAnalysis.DisallowNullAttribute",
            "System.Diagnostics.CodeAnalysis.NotNullIfNotNullAttribute",
            "System.Diagnostics.CodeAnalysis.DoesNotReturnAttribute",
            "System.Diagnostics.CodeAnalysis.DoesNotReturnIfAttribute",
        ];

        foreach (var name in expected)
        {
            var type = AbstractionsAssembly.GetType(name, throwOnError: false);
            Assert.True(type is not null, $"missing shim type: {name}");
            Assert.False(type!.IsPublic, $"{name} must be internal");
        }
    }

    [Fact]
    public void DateOnlyShim_DefinedInAbstractions()
    {
        var type = AbstractionsAssembly.GetType(
            "Nullco.Abstractions.Polyfills.DateOnly",
            throwOnError: false);

        Assert.NotNull(type);
        Assert.True(type!.IsValueType, "DateOnly shim must be a struct");
        Assert.False(type.IsPublic, "DateOnly shim must be internal");
    }

    [Fact]
    public void TimeOnlyShim_DefinedInAbstractions()
    {
        var type = AbstractionsAssembly.GetType(
            "Nullco.Abstractions.Polyfills.TimeOnly",
            throwOnError: false);

        Assert.NotNull(type);
        Assert.True(type!.IsValueType, "TimeOnly shim must be a struct");
        Assert.False(type.IsPublic, "TimeOnly shim must be internal");
    }

    // ---------- Cycle 3: shim の振る舞い (parse / ToString round-trip) ----------
    // internal shim は InternalsVisibleTo 経由で直接参照可能。
    // net8.0 BCL の DateOnly と曖昧にならないよう、 完全修飾名で書く。

    [Fact]
    public void DateOnlyShim_ConstructorStoresYearMonthDay()
    {
        var d = new global::Nullco.Abstractions.Polyfills.DateOnly(2026, 5, 17);
        Assert.Equal(2026, d.Year);
        Assert.Equal(5, d.Month);
        Assert.Equal(17, d.Day);
    }

    [Fact]
    public void DateOnlyShim_ToStringEmitsIso8601()
    {
        var d = new global::Nullco.Abstractions.Polyfills.DateOnly(2026, 5, 17);
        Assert.Equal("2026-05-17", d.ToString());
    }

    [Fact]
    public void DateOnlyShim_ParseRoundTrip()
    {
        var d = global::Nullco.Abstractions.Polyfills.DateOnly.Parse("2026-05-17");
        Assert.Equal(2026, d.Year);
        Assert.Equal(5, d.Month);
        Assert.Equal(17, d.Day);
    }

    [Fact]
    public void TimeOnlyShim_ConstructorStoresHourMinuteSecond()
    {
        var t = new global::Nullco.Abstractions.Polyfills.TimeOnly(14, 30, 45);
        Assert.Equal(14, t.Hour);
        Assert.Equal(30, t.Minute);
        Assert.Equal(45, t.Second);
    }

    [Fact]
    public void TimeOnlyShim_ToStringEmitsIso8601()
    {
        var t = new global::Nullco.Abstractions.Polyfills.TimeOnly(14, 30, 45);
        Assert.Equal("14:30:45", t.ToString());
    }

    [Fact]
    public void TimeOnlyShim_ParseRoundTrip()
    {
        var t = global::Nullco.Abstractions.Polyfills.TimeOnly.Parse("14:30:45");
        Assert.Equal(14, t.Hour);
        Assert.Equal(30, t.Minute);
        Assert.Equal(45, t.Second);
    }

    // ---------- Cycle 4: NullableAttributes の constructor 引数 ----------

    [Fact]
    public void MaybeNullWhenAttribute_HasBoolConstructor()
    {
        var type = AbstractionsAssembly.GetType(
            "System.Diagnostics.CodeAnalysis.MaybeNullWhenAttribute",
            throwOnError: true)!;

        var ctor = type.GetConstructor([typeof(bool)]);
        Assert.NotNull(ctor);
    }

    [Fact]
    public void NotNullWhenAttribute_HasBoolConstructor()
    {
        var type = AbstractionsAssembly.GetType(
            "System.Diagnostics.CodeAnalysis.NotNullWhenAttribute",
            throwOnError: true)!;

        var ctor = type.GetConstructor([typeof(bool)]);
        Assert.NotNull(ctor);
    }

    [Fact]
    public void NotNullIfNotNullAttribute_HasStringConstructor()
    {
        var type = AbstractionsAssembly.GetType(
            "System.Diagnostics.CodeAnalysis.NotNullIfNotNullAttribute",
            throwOnError: true)!;

        var ctor = type.GetConstructor([typeof(string)]);
        Assert.NotNull(ctor);
    }
}
