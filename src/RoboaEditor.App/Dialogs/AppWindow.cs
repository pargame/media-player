using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace RoboaEditor.App;

/// <summary>앱이 띄우는 창의 글 종류. 크기와 색은 Theme.xaml의 같은 이름 스타일이 정한다.</summary>
internal enum TextRole { DialogTitle, DialogText, DialogLabel, DialogNote }

/// <summary>
/// 본 창(MainWindow) 말고 앱이 띄우는 모든 창의 바탕. 글꼴, 색, 제목 줄, 띄우는 자리, Esc로 닫기를 여기서만 정하고,
/// 글과 단추와 띠도 여기 있는 것으로 만들어서 창마다 모양이 갈리지 않게 한다. 물려받는 창은 내용만 채운다.
/// </summary>
internal abstract class AppWindow : Window
{
    protected AppWindow(Window? owner)
    {
        Themes.EnsureApplied();
        if (owner is { IsLoaded: true }) Owner = owner;
        WindowStartupLocation = Owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        // AI가 다루는 동안에는 사람이 쓰던 창의 포커스를 뺏지 않는다.
        ShowActivated = !Automation.AutomationTools.SuppressFocus;
        ShowInTaskbar = false;
        FontFamily = (FontFamily)FindResource("TextFont");
        SetResourceReference(BackgroundProperty, "StageBrush");
        SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        SourceInitialized += (_, _) => Themes.ApplyTitleBar(this);
    }

    protected virtual bool ClosesOnEscape => true;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape || !ClosesOnEscape) return;
        e.Handled = true;
        Close();
    }

    protected TextBlock Words(string text, TextRole role) => new() { Text = text, Style = (Style)FindResource(role.ToString()) };

    /// <summary>알약 단추. main이면 그 창에서 가장 앞세울 일이라 강조색으로 그린다.</summary>
    protected Button Pill(string label, bool main, Action action, string? tip = null)
    {
        var button = new Button
        {
            Style = (Style)FindResource(main ? "DialogMainPill" : "DialogPill"),
            Content = label,
            ToolTip = tip,
        };
        button.Click += (_, _) => action();
        return button;
    }

    protected Button IconButton(string glyph, string tip, Action action)
    {
        var button = new Button { Style = (Style)FindResource("IconButton"), Content = glyph, ToolTip = tip };
        button.Click += (_, _) => action();
        return button;
    }

    protected TextBlock Glyph(string glyph, double size, Thickness margin) => new()
    {
        Text = glyph,
        FontFamily = (FontFamily)FindResource("IconFont"),
        FontSize = size,
        Margin = margin,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>창 가장자리에 붙는 띠(아래 단추 줄, 옆 설정 칸). line은 내용과 맞닿은 쪽에 긋는 금이다.</summary>
    protected static Border Strip(UIElement child, Thickness line, Thickness padding)
    {
        var strip = new Border { Child = child, BorderThickness = line, Padding = padding };
        strip.SetResourceReference(Border.BackgroundProperty, "BarBrush");
        strip.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");
        return strip;
    }
}

/// <summary>제목 줄 없이 둥근 상자만 띄우는 작은 창. 묻는 창과 업데이트 안내가 쓴다. 상자를 잡고 끌어 옮길 수 있다.</summary>
internal abstract class CardWindow : AppWindow
{
    private readonly Border _card;

    /// <summary>상자 안에 위에서 아래로 쌓는 내용.</summary>
    protected StackPanel Body { get; } = new();

    protected CardWindow(Window? owner) : base(owner)
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Content = _card = new Border { Style = (Style)FindResource("DialogCard"), Child = Body };
        _card.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        };
        Loaded += (_, _) => Motion.FadeIn(_card, rise: 6);
    }
}
