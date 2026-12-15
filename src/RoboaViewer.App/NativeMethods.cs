using System.Runtime.InteropServices;

namespace RoboaViewer.App;

internal static class NativeMethods
{
    public const int DwmUseImmersiveDarkMode = 20;
    public const int DwmCaptionColor = 35;
    public const int DwmTextColor = 36;

    [DllImport("user32.dll")]
    public static extern IntPtr SetFocus(IntPtr hwnd);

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
