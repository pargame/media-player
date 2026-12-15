using System.IO;
using System.Runtime.InteropServices;
using Gdi = System.Drawing;

namespace RoboaEditor.App.Automation;

/// <summary>
/// 이 앱의 창을 그림으로 뜬다. 화면을 찍는 것이 아니라 창에게 자기 모습을 그려 달라고(PrintWindow) 하므로,
/// 다른 창에 가려져 있어도 되고 마우스나 화면 앞쪽 순서를 건드리지 않는다. 웹 편집기와 동영상도 함께 그려진다.
/// </summary>
internal static class WindowCapture
{
    private const uint RenderFullContent = 2;
    // 이보다 작은 창(툴팁 등)은 뜨지 않는다.
    private const int MinimumSize = 40;

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    /// <summary>보이는 이 프로세스의 창을 앞에서부터(앱 창이 먼저 오도록 큰 창부터) 떠서 PNG(base64)로 돌려준다.</summary>
    public static List<string> CaptureProcessWindows()
    {
        var windows = new List<(IntPtr Handle, int Width, int Height)>();
        EnumWindows((hwnd, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(hwnd, out var process);
            if (process != Environment.ProcessId || !IsWindowVisible(hwnd) || !NativeMethods.GetWindowRect(hwnd, out var rect)) return true;
            int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
            if (width >= MinimumSize && height >= MinimumSize) windows.Add((hwnd, width, height));
            return true;
        }, IntPtr.Zero);
        return windows.OrderByDescending(w => w.Width * w.Height).Select(w => Capture(w.Handle, w.Width, w.Height)).OfType<string>().ToList();
    }

    private static string? Capture(IntPtr hwnd, int width, int height)
    {
        using var bitmap = new Gdi.Bitmap(width, height, Gdi.Imaging.PixelFormat.Format32bppRgb);
        using (var graphics = Gdi.Graphics.FromImage(bitmap))
        {
            var hdc = graphics.GetHdc();
            try
            {
                if (!PrintWindow(hwnd, hdc, RenderFullContent)) return null;
            }
            finally
            {
                graphics.ReleaseHdc(hdc);
            }
        }
        using var stream = new MemoryStream();
        bitmap.Save(stream, Gdi.Imaging.ImageFormat.Png);
        return Convert.ToBase64String(stream.ToArray());
    }
}
