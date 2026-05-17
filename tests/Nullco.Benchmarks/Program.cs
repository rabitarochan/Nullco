using BenchmarkDotNet.Running;

namespace Nullco.Benchmarks;

/// <summary>
/// Entry point. Use <c>BenchmarkSwitcher</c> so that callers can target a specific scenario:
///
///   dotnet run --project tests/Nullco.Benchmarks -c Release --                # interactive menu
///   dotnet run --project tests/Nullco.Benchmarks -c Release -- --filter '*'    # all benchmarks
///   dotnet run --project tests/Nullco.Benchmarks -c Release -- --filter '*GetById*'
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        var summary = BenchmarkSwitcher
            .FromAssembly(typeof(Program).Assembly)
            .Run(args);

        return summary.Any(s => s.HasCriticalValidationErrors) ? 1 : 0;
    }
}
