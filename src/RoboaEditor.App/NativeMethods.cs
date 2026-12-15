using System.Runtime.InteropServices;

namespace RoboaEditor.App;

internal static class NativeMethods
{
    public const int DwmUseImmersiveDarkMode = 20;
    public const int DwmCaptionColor = 35;
    public const int DwmTextColor = 36;

    [DllImport("user32.dll")]
    public static extern IntPtr SetFocus(IntPtr hwnd);

    public const int ShowRestore = 9;
    public const int AnyProcess = -1;

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll")]
    public static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hwnd);

    /// <summary>방금 사용자가 켠 이 프로세스가 가진, 창을 앞으로 올릴 권한을 다른 프로세스도 쓰게 한다.</summary>
    [DllImport("user32.dll")]
    public static extern bool AllowSetForegroundWindow(int processId);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static void SetDwmInt(IntPtr hwnd, int attribute, int value) =>
        DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));

    /// <summary>탐색기와 같은 방식으로 파일 이름을 비교한다("2.jpg"가 "10.jpg"보다 앞).</summary>
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    public static extern int StrCmpLogicalW(string a, string b);
}

internal sealed class NaturalFileNameComparer : IComparer<string>
{
    public static readonly NaturalFileNameComparer Instance = new();

    public int Compare(string? x, string? y) =>
        NativeMethods.StrCmpLogicalW(System.IO.Path.GetFileName(x) ?? "", System.IO.Path.GetFileName(y) ?? "");
}
