using System.Runtime.InteropServices;

namespace RoboaEditor.App.Automation;

/// <summary>
/// AI 연동으로 켠 앱의 창을 모두 화면 밖으로 밀어 둔다. 창을 포커스 없이 띄워도 Windows는 맨 앞에 올리고,
/// 저장 창 같은 대화 상자도 맨 앞에 뜨므로, 사람 눈에 띄지 않게 옮긴다.
/// 다만 어느 모니터에도 걸치지 않은 창은 WPF가 그리기를 멈춰 창 그림이 까맣게 나오므로,
/// 가장 오른쪽 모니터의 오른쪽 끝에 1픽셀만 걸쳐 둔다.
/// 보이지 않는 창이 키보드를 쥐면 사람이 다른 창에 치던 글자가 이 앱으로 들어오므로, 이 앱의 창은 아예 활성 창이 되지
/// 못하게 막는다. 그래도 맨 앞 창이 되어 버리면 바로 그 전에 맨 앞이던 창에 돌려준다.
/// </summary>
internal static class OffscreenWindows
{
    private const uint EventObjectShow = 0x8002;
    private const uint EventSystemForeground = 0x0003;
    private const int CbtHook = 5;
    private const int CbtActivate = 5;
    private const uint OutOfContext = 0x0000;
    private const int ObjectWindow = 0;
    // 화면에 걸쳐 두는 폭(물리 픽셀).
    private const int Overlap = 1;

    private delegate void WinEventProc(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module, WinEventProc callback, uint process, uint thread, uint flags);

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref NativeMethods.Rect rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWindowsHookEx(int hook, HookProc callback, IntPtr module, uint thread);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hwnd, ref Point point);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    // 콜백이 쓰레기 수집되지 않게 쥐고 있는다.
    private static WinEventProc? _callback;
    private static WinEventProc? _foregroundCallback;
    private static HookProc? _activateCallback;
    // 이 앱의 창이 아닌 것 가운데 마지막으로 맨 앞이던 창.
    private static IntPtr _lastForeground;

    /// <summary>창을 둘 자리(물리 픽셀): 가장 오른쪽 모니터의 오른쪽 끝에서 1픽셀 안쪽, 그 모니터의 위쪽.</summary>
    private static (int Left, int Top) Spot()
    {
        NativeMethods.Rect? rightmost = null;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr _, IntPtr _, ref NativeMethods.Rect rect, IntPtr _) =>
        {
            if (rightmost is not { } best || rect.Right > best.Right) rightmost = rect;
            return true;
        }, IntPtr.Zero);
        return rightmost is { } r ? (r.Right - Overlap, r.Top) : (0, 0);
    }

    /// <summary>
    /// 이 프로세스의 창이 나타날 때마다 화면 밖으로 옮기도록 건다. 알림은 거는 스레드(UI 스레드)의 메시지 루프로 오므로
    /// 대화 상자가 떠 있는 동안에도 받는다. UI 스레드에서 한 번 부른다.
    /// </summary>
    public static void Install()
    {
        if (_callback is not null) return;
        _callback = OnShow;
        SetWinEventHook(EventObjectShow, EventObjectShow, IntPtr.Zero, _callback, (uint)Environment.ProcessId, 0, OutOfContext);
        // 0이 아닌 값을 돌려주면 Windows가 그 창을 활성 창으로 만들지 않는다.
        _activateCallback = (code, wParam, lParam) => code == CbtActivate ? 1 : CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        SetWindowsHookEx(CbtHook, _activateCallback, IntPtr.Zero, GetCurrentThreadId());
        // 맨 앞 창이 바뀌는 것은 다른 프로그램의 창까지 모두 지켜봐야 돌려줄 창을 알 수 있다.
        _foregroundCallback = OnForeground;
        OnForeground(IntPtr.Zero, EventSystemForeground, NativeMethods.GetForegroundWindow(), ObjectWindow, 0, 0, 0);
        SetWinEventHook(EventSystemForeground, EventSystemForeground, IntPtr.Zero, _foregroundCallback, 0, 0, OutOfContext);
    }

    private static void OnForeground(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (hwnd == IntPtr.Zero) return;
        NativeMethods.GetWindowThreadProcessId(hwnd, out var process);
        if (process != Environment.ProcessId)
        {
            _lastForeground = hwnd;
            return;
        }
        // 이 순간에는 이 앱이 맨 앞이라서 맨 앞 창을 다른 창으로 넘길 수 있다.
        SetForegroundWindow(IsWindow(_lastForeground) ? _lastForeground : GetShellWindow());
    }

    private static void OnShow(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        const uint root = 2;
        if (idObject != ObjectWindow || hwnd == IntPtr.Zero || GetAncestor(hwnd, root) != hwnd) return;
        MoveOffscreen(hwnd);
    }

    /// <summary>
    /// 창이 아직 그 자리에 없으면 크기는 그대로 두고 옮긴다. 모니터에 걸치는 1픽셀은 창의 안쪽(클라이언트 영역)이어야 한다.
    /// Windows 기본 제목 줄을 쓰는 창은 왼쪽에 보이지 않는 테두리가 있어서, 창 모서리만 걸치면 안쪽이 모두 화면 밖이라 WPF가 그리지 않는다.
    /// </summary>
    public static void MoveOffscreen(IntPtr hwnd)
    {
        var (left, top) = Spot();
        if (!NativeMethods.GetWindowRect(hwnd, out var rect)) return;
        var inside = new Point();
        if (ClientToScreen(hwnd, ref inside)) left -= Math.Max(0, inside.X - rect.Left);
        if (rect.Left == left && rect.Top == top) return;
        NativeMethods.MoveWindow(hwnd, left, top);
    }
}
