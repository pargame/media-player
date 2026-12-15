using System.Runtime.CompilerServices;

namespace RoboaViewer.Tests;

public sealed class CheckFailed(string message) : Exception(message);

internal static class Check
{
    public static void Equal<T>(T expected, T actual, [CallerArgumentExpression(nameof(actual))] string what = "")
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new CheckFailed($"{what}: 기대 '{expected}', 실제 '{actual}'");
    }

    public static void True(bool condition, [CallerArgumentExpression(nameof(condition))] string what = "")
    {
        if (!condition) throw new CheckFailed($"{what}: 거짓");
    }

    public static void Rows(IEnumerable<IEnumerable<string>> expected, IEnumerable<IEnumerable<string>> actual,
        [CallerArgumentExpression(nameof(actual))] string what = "")
    {
        static string Join(IEnumerable<IEnumerable<string>> rows) => string.Join(" / ", rows.Select(r => string.Join("|", r)));
        var (e, a) = (Join(expected), Join(actual));
        if (e != a) throw new CheckFailed($"{what}:\n    기대 {e}\n    실제 {a}");
    }
}
