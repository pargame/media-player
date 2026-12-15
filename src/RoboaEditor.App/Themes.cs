using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace RoboaEditor.App;

/// <summary>
/// 화면 색 묶음 하나. 바탕이 되는 색만 정하고, 마우스를 올렸을 때의 옅은 덧칠이나 고른 칸의 색처럼 거기서 나오는 색은
/// <see cref="Themes"/>가 만든다.
/// </summary>
internal sealed record Theme(
    string Key, string Name, bool Dark,
    string Stage, string Bar, string Chip, string ChipBorder, string Divider,
    string Text, string TextSecondary, string TextFaint,
    string Accent, string Accent2, string OnAccent,
    string Table, string TableRow, string TableAltRow, string TableEdit, string GridLine,
    string Menu, string MenuBorder, string MenuHover);

/// <summary>
/// 테마 목록과 적용. 색은 앱 리소스에 이름으로 넣고 XAML은 DynamicResource로 읽으므로, 켜 둔 채로 바꿔도 화면이 바로 바뀐다.
/// 색 리소스는 여기에서만 만든다(Theme.xaml에는 모양만 있다).
/// </summary>
internal static class Themes
{
    public static IReadOnlyList<Theme> All { get; } =
    [
        new("dark", "다크", true,
            "#1F1F23", "#2B2B30", "#38383E", "#4A4A52", "#3C3C43",
            "#F3F3F5", "#B0B0B9", "#7A7A84",
            "#4CC2FF", "#7A8CFF", "#0B0B10",
            "#26262B", "#29292E", "#2E2E34", "#3A3A41", "#3C3C43",
            "#34343A", "#4A4A52", "#44444C"),
        new("navy", "남색", true,
            "#16202C", "#1F2C3B", "#2A3A4D", "#3B4E65", "#2F4054",
            "#EEF3F8", "#9DB0C4", "#64788D",
            "#5CC8FF", "#7FA0FF", "#08131E",
            "#1A2632", "#1D2A37", "#21303F", "#2D3E52", "#2F4054",
            "#26364A", "#3B4E65", "#32465E"),
        new("light", "라이트", false,
            "#F0F1F4", "#FFFFFF", "#EEEFF3", "#D3D5DC", "#DFE1E7",
            "#1C1D21", "#5E616B", "#9A9DA7",
            "#0A6CCB", "#5B5FD6", "#FFFFFF",
            "#FFFFFF", "#FFFFFF", "#F6F7F9", "#FFFFFF", "#E1E3E8",
            "#FFFFFF", "#D3D5DC", "#ECEDF1"),
        new("cream", "크림", false,
            "#EEE6D6", "#FBF6EB", "#F0E8D8", "#D6C9AF", "#E0D5BF",
            "#3B3024", "#76664F", "#A89A82",
            "#B0611B", "#C8892A", "#FFFFFF",
            "#FCF8EF", "#FCF8EF", "#F6EFE1", "#FFFFFF", "#E0D5BF",
            "#FDF9F0", "#D6C9AF", "#F0E8D8"),
    ];

    /// <summary>Windows의 앱 모드(밝게·어둡게)를 따라가는 선택지의 키. 기본값이다.</summary>
    public const string SystemKey = "system";

    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    /// <summary>설정 메뉴에 보일 선택지. 맨 앞이 시스템이고 나머지는 All이다.</summary>
    public static IReadOnlyList<(string Key, string Name)> Choices { get; } =
        [(SystemKey, "시스템 설정에 맞춤"), .. All.Select(t => (t.Key, t.Name))];

    /// <summary>화면에 적용된 색 묶음. 시스템을 골랐으면 그때의 Windows 설정에 맞는 것이다.</summary>
    public static Theme Current { get; private set; } = All[0];

    /// <summary>사용자가 고른 선택지의 키(SystemKey이거나 All의 키).</summary>
    public static string Selected { get; private set; } = SystemKey;

    private static bool _applied;
    private static bool _watching;

    /// <summary>모르는 키는 시스템으로 본다.</summary>
    public static string Normalize(string? key) => All.Any(t => t.Key == key) ? key! : SystemKey;

    /// <summary>선택지의 키를 색 묶음으로 바꾼다. 시스템이면 Windows가 어둡게일 때 다크, 밝게일 때 라이트다.</summary>
    public static Theme Resolve(string key, bool systemDark) =>
        All.FirstOrDefault(t => t.Key == key) ?? All.First(t => t.Key == (systemDark ? "dark" : "light"));

    /// <summary>Windows의 앱 모드가 어둡게인지. 값을 읽지 못하면 밝게로 본다(Windows의 기본값).</summary>
    private static bool SystemIsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            return false;
        }
    }

    /// <summary>아직 적용한 테마가 없으면 설정에 저장된 테마를 적용한다. 창을 만들기 전에 부른다.</summary>
    public static void EnsureApplied()
    {
        if (!_applied) Select(Settings.Current.Theme);
    }

    /// <summary>선택지를 골라 적용한다. 시스템을 골라 둔 동안에는 Windows 설정이 바뀌면 따라 바뀐다.</summary>
    public static void Select(string? key)
    {
        Selected = Normalize(key);
        Apply(Resolve(Selected, SystemIsDark()));
        if (_watching) return;
        _watching = true;
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category != UserPreferenceCategory.General || Selected != SystemKey) return;
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                var theme = Resolve(SystemKey, SystemIsDark());
                if (theme == Current) return;
                Apply(theme);
                foreach (Window window in Application.Current.Windows) ApplyTitleBar(window);
            });
        };
    }

    /// <summary>적용한 색 묶음이 바뀌었다. WPF 밖에서 그리는 화면(웹 편집기)이 따라 바꾼다.</summary>
    public static event Action? Changed;

    private static void Apply(Theme theme)
    {
        _applied = true;
        Current = theme;
        Changed?.Invoke();
        var resources = Application.Current.Resources;
        // 덧칠 색: 어두운 테마에서는 흰색을, 밝은 테마에서는 검은색을 옅게 얹는다.
        var ink = theme.Dark ? Colors.White : Colors.Black;
        var stage = Parse(theme.Stage);
        var accent = Parse(theme.Accent);

        resources["AccentColor"] = accent;
        Set("AccentBrush", accent);
        var gradient = new LinearGradientBrush(accent, Parse(theme.Accent2), new Point(0, 0), new Point(1, 1));
        gradient.Freeze();
        resources["AccentGradient"] = gradient;
        Set("OnAccentBrush", Parse(theme.OnAccent));

        Set("StageBrush", stage);
        Set("BarBrush", Parse(theme.Bar));
        Set("ChipBrush", Parse(theme.Chip));
        Set("ChipBorderBrush", Parse(theme.ChipBorder));
        Set("DividerBrush", Parse(theme.Divider));
        Set("TextPrimaryBrush", Parse(theme.Text));
        Set("TextSecondaryBrush", Parse(theme.TextSecondary));
        Set("TextFaintBrush", Parse(theme.TextFaint));

        Set("InkBrush", ink);
        Set("HoverBrush", With(ink, theme.Dark ? 0x15 : 0x10));
        Set("PressedBrush", With(ink, 0x0B));
        Set("TrackBrush", With(ink, theme.Dark ? 0x4D : 0x33));
        Set("ScrollThumbBrush", With(ink, 0x55));
        Set("ScrollThumbHoverBrush", With(ink, 0x88));
        Set("ToggleOffBrush", Parse(theme.ChipBorder));
        Set("ToggleKnobBrush", theme.Dark ? Parse("#D8D8DE") : Colors.White);
        Set("KnobBrush", theme.Dark ? Colors.White : accent);

        Set("MenuBrush", Parse(theme.Menu));
        Set("MenuBorderBrush", Parse(theme.MenuBorder));
        Set("MenuHoverBrush", Parse(theme.MenuHover));

        Set("TableBrush", Parse(theme.Table));
        Set("TableRowBrush", Parse(theme.TableRow));
        Set("TableAltRowBrush", Parse(theme.TableAltRow));
        Set("TableEditBrush", Parse(theme.TableEdit));
        Set("GridLineBrush", Parse(theme.GridLine));
        Set("SelectionBrush", With(accent, 0x33));

        Set("ScrimBrush", With(stage, 0xA0));
        Set("DropScrimBrush", With(stage, 0xD0));
        Set("DropFillBrush", With(accent, 0x14));

        void Set(string key, Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            resources[key] = brush;
        }
    }

    /// <summary>창 제목 줄을 지금 테마의 막대 색과 글자색에 맞춘다. 창이 만들어진 뒤와 테마를 바꾼 뒤에 부른다.</summary>
    public static void ApplyTitleBar(Window window)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        static int Rgb(Color c) => c.R | c.G << 8 | c.B << 16;
        NativeMethods.SetDwmInt(hwnd, NativeMethods.DwmUseImmersiveDarkMode, Current.Dark ? 1 : 0);
        NativeMethods.SetDwmInt(hwnd, NativeMethods.DwmCaptionColor, Rgb(Parse(Current.Bar)));
        NativeMethods.SetDwmInt(hwnd, NativeMethods.DwmTextColor, Rgb(Parse(Current.Text)));
    }

    private static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    private static Color With(Color color, int alpha) => Color.FromArgb((byte)alpha, color.R, color.G, color.B);
}
