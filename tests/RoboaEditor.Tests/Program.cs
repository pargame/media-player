using System.Globalization;
using System.Reflection;
using RoboaEditor.Tests;

// 숫자·날짜 모양이 PC 설정에 따라 달라지지 않도록 한국어 설정으로 고정한다.
CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = new CultureInfo("ko-KR");

var filter = args.FirstOrDefault();
var failed = 0;
var count = 0;
var tests = typeof(Check).Assembly.GetTypes()
    .Where(t => t.Name.EndsWith("Tests", StringComparison.Ordinal))
    .OrderBy(t => t.Name)
    .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly).OrderBy(m => m.MetadataToken));
foreach (var test in tests)
{
    var name = $"{test.DeclaringType!.Name}.{test.Name}";
    if (filter is not null && !name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
    count++;
    try
    {
        test.Invoke(null, null);
        Console.WriteLine($"통과  {name}");
    }
    catch (TargetInvocationException ex)
    {
        failed++;
        var inner = ex.InnerException!;
        Console.WriteLine($"실패  {name}\n    {(inner is CheckFailed ? inner.Message : inner.ToString())}");
    }
}
UiThread.Shutdown();
Console.WriteLine(failed == 0 ? $"모두 통과했어요 ({count}개)" : $"{count}개 중 {failed}개가 실패했어요");
return failed == 0 ? 0 : 1;
