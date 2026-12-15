using RoboaViewer.App;

namespace RoboaViewer.Tests;

public static class SingleInstanceTests
{
    private static string NewName() => $"RoboaViewer.Tests.{Guid.NewGuid():N}";

    public static void 먼저_켜진_앱이_있으면_자리를_차지하지_못한다()
    {
        var name = NewName();
        using var first = SingleInstance.Claim(name);
        Check.True(first is not null, "처음에는 차지한다");
        using var second = SingleInstance.Claim(name);
        Check.True(second is null, "두 번째는 차지하지 못한다");
    }

    public static void 나중에_켜진_앱이_넘긴_파일을_차례로_받는다()
    {
        var name = NewName();
        using var first = SingleInstance.Claim(name)!;
        var received = new List<IReadOnlyList<string>>();
        using var arrived = new SemaphoreSlim(0);
        first.Listen(paths =>
        {
            lock (received) received.Add(paths);
            arrived.Release();
        });

        // 여러 번 더블클릭한 것처럼 잇달아 보내도 하나도 빠지지 않는다. 파일 없이 켠 것은 빈 목록으로 온다.
        Check.True(SingleInstance.Send(name, [@"C:\자료\단가표.xlsx", @"C:\자료\사진 1.png"]), "첫 요청을 넘긴다");
        Check.True(SingleInstance.Send(name, []), "빈 요청을 넘긴다");
        Check.True(SingleInstance.Send(name, [@"C:\자료\단가표.xlsx"]), "세 번째 요청을 넘긴다");
        for (var i = 0; i < 3; i++) Check.True(arrived.Wait(TimeSpan.FromSeconds(10)), $"{i + 1}번째 요청이 도착한다");

        Check.Equal(@"C:\자료\단가표.xlsx|C:\자료\사진 1.png", string.Join("|", received[0]));
        Check.Equal(0, received[1].Count);
        Check.Equal(@"C:\자료\단가표.xlsx", string.Join("|", received[2]));
    }

    public static void 받을_앱이_없으면_넘기지_못했다고_알린다()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Check.True(!SingleInstance.Send(NewName(), [@"C:\자료\단가표.xlsx"]), "받는 쪽이 없으면 false");
        Check.True(watch.Elapsed < TimeSpan.FromSeconds(15), "한없이 기다리지 않는다");
    }
}
