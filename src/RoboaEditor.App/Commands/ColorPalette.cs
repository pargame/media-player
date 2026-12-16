using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace RoboaEditor.App;

/// <summary>색을 고르는 펼침 판. 자주 쓰는 색을 진하기대로 늘어놓고, 맨 아래에 색 번호(#RRGGBB)를 직접 적는 칸을 둔다.</summary>
internal sealed class ColorPalette : StackPanel
{
    // 열마다 한 색상이고 아래로 갈수록 진하다. 첫 열은 무채색이다.
    private static readonly string[][] Shades =
    [
        ["#FFFFFF", "#FCE4E4", "#FDEBD8", "#FFF9D6", "#E3F4E1", "#DDF3F5", "#DDE8FB", "#ECE3F8"],
        ["#D9DBE1", "#F5B5B3", "#F9CFA3", "#FFEE93", "#B2DFAE", "#A6DEE3", "#A9C6F5", "#CFB6EE"],
        ["#9A9DA7", "#E97471", "#F2A154", "#FBD437", "#6FBF69", "#52BFC8", "#5C93E8", "#A07ADB"],
        ["#5E616B", "#D32F2F", "#E07B1A", "#D9A800", "#388E3C", "#15919C", "#344DA0", "#6D3FC0"],
        ["#000000", "#8E1B1B", "#94500D", "#8A6B00", "#1F5E23", "#0B5C63", "#141D3D", "#43247D"],
    ];

    /// <param name="none">색을 빼는 단추의 이름("자동", "채우기 없음").</param>
    /// <param name="pick">고른 색. 빼면 빈 글자.</param>
    public ColorPalette(string none, Action<string> pick)
    {
        var clear = new Button { Style = (Style)FindResource("DialogPill"), Content = none, Margin = new Thickness(0, 0, 0, 8) };
        clear.Click += (_, _) => pick("");
        Children.Add(clear);
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = Shades[0].Length };
        foreach (var color in Shades.SelectMany(row => row))
        {
            var dot = new Border
            {
                Width = 22,
                Height = 22,
                Margin = new Thickness(2),
                CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(1),
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)),
                Cursor = Cursors.Hand,
                ToolTip = color,
            };
            dot.SetResourceReference(Border.BorderBrushProperty, "ChipBorderBrush");
            dot.MouseLeftButtonUp += (_, _) => pick(color);
            grid.Children.Add(dot);
        }
        Children.Add(grid);
        var box = new TextBox { Style = (Style)FindResource("TableBarBox"), Margin = new Thickness(2, 8, 2, 0), ToolTip = "색 번호를 적고 Enter(예: #344DA0)", MaxLength = 7 };
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (Normalize(box.Text) is { } color) pick(color);
        };
        var hint = new TextBlock { Text = "색 번호 #344DA0", FontSize = 12, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 8, 0, 0) };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        box.TextChanged += (_, _) => hint.Visibility = box.Text.Length > 0 ? Visibility.Hidden : Visibility.Visible;
        Children.Add(new Grid { Children = { box, hint } });
    }

    /// <summary>"344da0"나 "#344DA0"을 "#344DA0"으로 맞춘다. 색 번호가 아니면 null.</summary>
    public static string? Normalize(string text)
    {
        text = text.Trim().TrimStart('#');
        return text.Length == 6 && text.All(char.IsAsciiHexDigit) ? "#" + text.ToUpperInvariant() : null;
    }
}
