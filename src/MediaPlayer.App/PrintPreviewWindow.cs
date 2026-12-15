using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace MediaPlayer.App;

/// <summary>
/// 인쇄 미리보기. 종이에 찍힐 모양을 한 쪽씩 보여 주고, 세로·가로를 바꿔 볼 수 있다. [인쇄]를 누르면 Windows 인쇄 창을 띄우고,
/// 거기서 인쇄를 고르면 그 창을 <see cref="Accepted"/>에 담고 닫힌다. 실제 인쇄는 부른 쪽이 한다.
/// </summary>
internal sealed class PrintPreviewWindow : Window
{
    private readonly PrintJob _job;
    private readonly PageHost _host = new();
    private readonly Border _sheet;
    private readonly TextBlock _pageText = new() { VerticalAlignment = VerticalAlignment.Center, MinWidth = 72, TextAlignment = TextAlignment.Center, FontSize = 13 };
    private readonly TextBlock _note = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
    private readonly Button _previous;
    private readonly Button _next;
    private readonly ToggleButton _portrait;
    private readonly ToggleButton _landscape;
    private PrintPaper _paper;
    private PrintPages _pages;
    private int _version;

    public PrintPreviewWindow(PrintJob job, PrintPaper paper)
    {
        _job = job;
        _paper = paper;
        _pages = job.Layout(paper);

        Title = $"인쇄 미리보기 - {job.Name}";
        Width = 860;
        Height = 820;
        MinWidth = 560;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = (FontFamily)FindResource("TextFont");
        SetResourceReference(BackgroundProperty, "StageBrush");
        SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        SourceInitialized += (_, _) => Themes.ApplyTitleBar(this);

        // 종이는 테마와 상관없이 흰색이다. 창 크기에 맞춰 통째로 줄여 보여 준다.
        _sheet = new Border
        {
            Background = Brushes.White,
            Child = _host,
            Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 2, Opacity = 0.35 },
        };
        _note.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        var stage = new Grid { Children = { new Viewbox { Margin = new Thickness(28), Child = _sheet }, _note } };

        _previous = IconButton("", "이전 쪽 (←, PageUp)", () => Show(Current - 1));
        _next = IconButton("", "다음 쪽 (→, PageDown)", () => Show(Current + 1));
        _portrait = Chip("세로", () => SetLandscape(false));
        _landscape = Chip("가로", () => SetLandscape(true));
        var print = new Button
        {
            Style = (Style)FindResource("AccentButton"),
            Content = "인쇄",
            ToolTip = "프린터를 고르고 인쇄 (Enter)",
            MinWidth = 96,
            Margin = new Thickness(12, 0, 0, 0),
        };
        print.Click += (_, _) => Print();
        var cancel = new Button { Style = (Style)FindResource("SecondaryButton"), Content = "닫기", MinWidth = 80, Margin = new Thickness(8, 0, 0, 0) };
        cancel.Click += (_, _) => Close();

        var bar = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(16, 10, 16, 10) };
        bar.SetResourceReference(Border.BackgroundProperty, "BarBrush");
        bar.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");
        var left = new StackPanel { Orientation = Orientation.Horizontal, Children = { _previous, _pageText, _next } };
        var middle = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Children = { _portrait, _landscape } };
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { print, cancel } };
        var row = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition() },
            Children = { left, middle, right },
        };
        Grid.SetColumn(middle, 1);
        Grid.SetColumn(right, 2);
        bar.Child = row;

        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);
        root.Children.Add(stage);
        Content = root;

        PreviewKeyDown += OnKey;
        stage.MouseWheel += (_, e) => Show(Current + (e.Delta < 0 ? 1 : -1));
        Show(0);
    }

    /// <summary>지금 보고 있는 쪽(0부터).</summary>
    public int Current { get; private set; }

    public PrintPaper Paper => _paper;

    /// <summary>사용자가 인쇄를 고른 Windows 인쇄 창. 그냥 닫았으면 null이다.</summary>
    public PrintDialog? Accepted { get; private set; }

    private Button IconButton(string glyph, string tip, Action action)
    {
        var button = new Button { Style = (Style)FindResource("IconButton"), Content = glyph, ToolTip = tip };
        button.Click += (_, _) => action();
        return button;
    }

    private ToggleButton Chip(string text, Action action)
    {
        var chip = new ToggleButton { Style = (Style)FindResource("ChipToggle"), Content = text, Margin = new Thickness(3, 0, 3, 0) };
        chip.Click += (_, _) => action();
        return chip;
    }

    private void SetLandscape(bool landscape)
    {
        if (_paper.IsLandscape != landscape)
        {
            _paper = _paper.Turned();
            _pages = _job.Layout(_paper);
        }
        Show(Current);
    }

    private async void Show(int index)
    {
        var count = _pages.Count;
        Current = Math.Clamp(index, 0, Math.Max(0, count - 1));
        var version = ++_version;
        _portrait.IsChecked = !_paper.IsLandscape;
        _landscape.IsChecked = _paper.IsLandscape;
        _pageText.Text = count == 0 ? "" : $"{Current + 1:N0} / {count:N0}";
        _previous.IsEnabled = Current > 0;
        _next.IsEnabled = Current < count - 1;
        _sheet.Width = _paper.Width;
        _sheet.Height = _paper.Height;
        if (count == 0)
        {
            _host.Page = null;
            _note.Text = "인쇄할 내용이 없어요";
            return;
        }
        try
        {
            var loading = _pages.Page(Current);
            // 문서의 쪽은 그리는 데 시간이 걸린다. 그동안 앞 쪽을 그대로 두면 넘어간 줄 모르므로 비우고 알린다.
            if (!loading.IsCompleted)
            {
                _host.Page = null;
                _note.Text = "쪽을 그리는 중이에요";
            }
            var page = await loading;
            if (version != _version) return;
            _host.Page = page;
            _note.Text = "";
        }
        catch (Exception ex)
        {
            if (version != _version) return;
            _host.Page = null;
            _note.Text = $"쪽을 그리지 못했어요: {ex.Message}";
        }
    }

    private void Print()
    {
        if (_pages.Count == 0) return;
        var dialog = new PrintDialog();
        if (_pages.Count > 1)
        {
            dialog.UserPageRangeEnabled = true;
            dialog.CurrentPageEnabled = true;
            dialog.MinPage = 1;
            dialog.MaxPage = (uint)_pages.Count;
        }
        try
        {
            dialog.PrintTicket.PageOrientation = _paper.IsLandscape ? PageOrientation.Landscape : PageOrientation.Portrait;
        }
        catch (PrintSystemException)
        {
        }
        if (dialog.ShowDialog() != true) return;
        Accepted = dialog;
        Close();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.Enter: Print(); break;
            case Key.P when Keyboard.Modifiers.HasFlag(ModifierKeys.Control): Print(); break;
            case Key.Left or Key.Up or Key.PageUp: Show(Current - 1); break;
            case Key.Right or Key.Down or Key.PageDown: Show(Current + 1); break;
            case Key.Home: Show(0); break;
            case Key.End: Show(_pages.Count - 1); break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>그려 둔 쪽(Visual) 하나를 화면에 올려 주는 자리.</summary>
    private sealed class PageHost : FrameworkElement
    {
        private Visual? _page;

        public Visual? Page
        {
            set
            {
                if (_page is not null) RemoveVisualChild(_page);
                _page = value;
                if (value is not null) AddVisualChild(value);
            }
        }

        protected override int VisualChildrenCount => _page is null ? 0 : 1;

        protected override Visual GetVisualChild(int index) => _page!;
    }
}
