using System;

namespace Nullco.IntegrationTests.Docker;

/// <summary>
/// v3.3 PR#18 H-15: Testcontainers ベースの実 DB テストで Docker が利用できない環境
/// (CI minimal runner や開発者ローカル) の判定。 fixture 起動の前段で評価し、
/// 取得できる SkipReason を <see cref="Skip.If(bool, string)"/> 等に渡して xunit に skip させる。
///
/// 判定ロジック:
/// 1. 環境変数 <c>NULLCO_SKIP_DOCKER=true</c> が設定されていれば常に skip。
///    (開発機 / 低速ネットワークで一時的に container 起動を避けたい場合の opt-out)
/// 2. それ以外は <c>null</c> を返す。 実際の起動失敗は fixture 側 try/catch で
///    catch して reason 文字列を生成する。
/// </summary>
internal static class DockerAvailability
{
    public const string SkipEnvVar = "NULLCO_SKIP_DOCKER";

    /// <summary>環境変数による explicit skip 指示が出ているかを返す。</summary>
    public static string? ExplicitSkipReason()
    {
        var value = Environment.GetEnvironmentVariable(SkipEnvVar);
        if (string.IsNullOrEmpty(value)) return null;
        if (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "1", StringComparison.Ordinal)
            || string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase))
        {
            return $"{SkipEnvVar}={value} (explicit opt-out)";
        }
        return null;
    }
}
