using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace RoboaEditor.App.Automation;

/// <summary>
/// AI 연동으로 켜는 앱을 사람이 보는 화면과 분리된 Windows 데스크톱에서 띄운다. 그 안의 창은 대화 상자까지 모두 사람의 화면과
/// 작업 표시줄에 나타나지 않고, 키보드 포커스도 그 데스크톱 안에서만 오간다.
/// 데스크톱은 그 안에서 도는 프로세스가 모두 끝나면 Windows가 없앤다.
/// </summary>
internal static class BackgroundDesktop
{
    private static readonly string Name = AppInfo.Name + ".Background";
    private const uint GenericAll = 0x10000000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string? Reserved;
        public string? Desktop;
        public string? Title;
        public int X, Y, Width, Height, CharsX, CharsY, Fill, Flags;
        public short ShowWindow, ReservedSize;
        public IntPtr ReservedData, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktopW(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr security);

    [DllImport("user32.dll")]
    private static extern bool CloseDesktop(IntPtr desktop);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(string application, StringBuilder command, IntPtr processSecurity, IntPtr threadSecurity,
        bool inheritHandles, uint flags, IntPtr environment, string? folder, ref StartupInfo startup, out ProcessInformation process);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern uint WaitForInputIdle(IntPtr process, uint milliseconds);

    /// <summary>
    /// 실행 파일을 분리된 데스크톱에서 켠다. 이 프로세스의 표준 입출력은 물려주지 않는다. 물려주면 켜진 앱이 AI 도구와의 연결을 쥐고 있어서
    /// 세션이 끝나도 닫히지 않는다.
    /// </summary>
    public static void Start(string executable, string arguments)
    {
        // 같은 이름의 데스크톱이 이미 있으면 그것을 연다.
        var desktop = CreateDesktopW(Name, IntPtr.Zero, IntPtr.Zero, 0, GenericAll, IntPtr.Zero);
        if (desktop == IntPtr.Zero) throw Failure();
        try
        {
            var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = Name };
            if (!CreateProcessW(executable, new StringBuilder($"\"{executable}\" {arguments}"), IntPtr.Zero, IntPtr.Zero, false, 0,
                    IntPtr.Zero, null, ref startup, out var process)) throw Failure();
            // 켜진 앱이 데스크톱에 붙기 전에 손을 놓으면 데스크톱이 없어질 수 있다.
            WaitForInputIdle(process.Process, 10_000);
            CloseHandle(process.Thread);
            CloseHandle(process.Process);
        }
        finally
        {
            CloseDesktop(desktop);
        }

        static InvalidOperationException Failure()
        {
            var error = new Win32Exception(Marshal.GetLastWin32Error());
            return new InvalidOperationException($"백그라운드에서 앱을 켜지 못했어요: {error.Message}", error);
        }
    }
}
