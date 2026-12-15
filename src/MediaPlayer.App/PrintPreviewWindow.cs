using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace MediaPlayer.App;

/// <summary>
/// 인쇄 미리보기. 종이에 찍힐 모양을 한 쪽씩 보여 주고, 프린터를 고르고 세로·가로를 바꿔 볼 수 있다. [인쇄]를 누르면 고른 프린터로
/// Windows 인쇄 창을 띄우고, 거기서 인쇄를 고르면 그 창을 <see cref="Accepted"/>에 담고 닫힌다. 실제 인쇄는 부른 쪽이 한다.
/// 종이에 찍는 프린터가 하나도 없으면 그렇다고 알리고, Windows 설정에서 프린터를 등록하게 이끈다.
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
    private readonly Button _printerButton;
    private readonly TextBlock _printerName = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170 };
    private readonly Button _print;
    private readonly Border _notice;
    private readonly TextBlock _noticeText = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 13, TextWrapping = TextWrapping.Wrap };
    private IReadOnlyList<PrinterInfo> _printers;
    private bool _addingPrinter;
    private PrintPaper _paper;
    private PrintPages _pages;
    private int _version;

    public PrintPreviewWindow(PrintJob job, IReadOnlyList<PrinterInfo> printers, PrintPaper paper)
    {
        _job = job;
        _printers = printers;
        Printer = Printers.Preferred(printers);
        _paper = paper;
        _pages = job.Layout(paper);

        Title = $"인쇄 미리보기 - {job.Name}";
        Width = 920;
        Height = 820;
        MinWidth = 760;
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
        _print = new Button
        {
            Style = (Style)FindResource("AccentButton"),
            ToolTip = "매수와 쪽 범위를 고르고 인쇄 (Enter)",
            MinWidth = 96,
            Margin = new Thickness(12, 0, 0, 0),
        };
        _print.Click += (_, _) => Print();

        // 프린터 고르기: 누르면 등록된 프린터 목록과 "프린터 추가"가 메뉴로 뜬다.
        _printerButton = new Button
        {
            Style = (Style)FindResource("SecondaryButton"),
            ToolTip = "인쇄할 프린터 고르기",
            Margin = new Thickness(0, 0, 10, 0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { Glyph("\uE749", 14, new Thickness(0, 0, 8, 0)), _printerName, Glyph("\uE70D", 10, new Thickness(8, 1, 0, 0)) },
            },
        };
        _printerButton.Click += (_, _) => BuildPrinterMenu().IsOpen = true;

        var add = new Button
        {
            Style = (Style)FindResource("SecondaryButton"),
            Content = "프린터 추가",
            ToolTip = "Windows 설정에서 프린터를 찾아 등록해요",
            Margin = new Thickness(14, 0, 0, 0),
        };
        add.Click += (_, _) => AddPrinter();
        _notice = new Border
        {
            VerticalAlignment = VerticalAlignment.Top,
            Padding = new Thickness(16, 9, 12, 9),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Children = { _noticeText, add } },
        };
        _notice.SetResourceReference(Border.BackgroundProperty, "BarBrush");
        _notice.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");
        var cancel = new Button { Style = (Style)FindResource("SecondaryButton"), Content = "닫기", MinWidth = 80, Margin = new Thickness(8, 0, 0, 0) };
        cancel.Click += (_, _) => Close();

        var bar = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(16, 10, 16, 10) };
        bar.SetResourceReference(Border.BackgroundProperty, "BarBrush");
        bar.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");
        var left = new StackPanel { Orientation = Orientation.Horizontal, Children = { _previous, _pageText, _next } };
        var middle = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Children = { _printerButton, _portrait, _landscape } };
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { _print, cancel } };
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
        DockPanel.SetDock(_notice, Dock.Top);
        root.Children.Add(_notice);
        root.Children.Add(stage);
        Content = root;

        // 프린터를 등록하러 Windows 설정에 다녀오면 목록을 다시 읽는다.
        Activated += (_, _) =>
        {
            if (_addingPrinter) ReloadPrinters();
        };
        UpdatePrinterUi();

        PreviewKeyDown += OnKey;
        stage.MouseWheel += (_, e) => Show(Current + (e.Delta < 0 ? 1 : -1));
        Show(0);
    }

    /// <summary>지금 보고 있는 쪽(0부터).</summary>
    public int Current { get; private set; }

    public PrintPaper Paper => _paper;

    /// <summary>지금 고른 프린터. 등록된 프린터가 하나도 없으면 null이다.</summary>
    public PrinterInfo? Printer { get; private set; }

    private TextBlock Glyph(string glyph, double size, Thickness margin) => new()
    {
        Text = glyph,
        FontFamily = (FontFamily)FindResource("IconFont"),
        FontSize = size,
        Margin = margin,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private ContextMenu BuildPrinterMenu()
    {
        var menu = new ContextMenu { PlacementTarget = _printerButton, Placement = PlacementMode.Top };
        foreach (var printer in _printers)
        {
            var mark = Glyph(printer == Printer ? "\uE73E" : "", 13, default);
            mark.Width = 24;
            var item = new MenuItem
            {
                Header = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children = { mark, new TextBlock { Text = printer.Label, VerticalAlignment = VerticalAlignment.Center } },
                },
            };
            item.Click += (_, _) => SelectPrinter(printer);
            menu.Items.Add(item);
        }
        if (_printers.Count > 0) menu.Items.Add(new Separator());
        var add = new MenuItem { Header = new TextBlock { Text = "프린터 추가…", Margin = new Thickness(24, 0, 0, 0) } };
        add.Click += (_, _) => AddPrinter();
        menu.Items.Add(add);
        return menu;
    }

    /// <summary>프린터를 바꾸면 그 프린터의 용지로 쪽을 다시 나눈다. 보고 있던 세로·가로는 그대로 둔다.</summary>
    private async void SelectPrinter(PrinterInfo printer)
    {
        Printer = printer;
        UpdatePrinterUi();
        var paper = await Task.Run(() => PrintPaper.Of(printer.FullName));
        if (Printer != printer) return;
        _paper = paper.IsLandscape == _paper.IsLandscape ? paper : paper.Turned();
        _pages = _job.Layout(_paper);
        Show(Current);
    }

    private void AddPrinter()
    {
        if (Printers.OpenSettings())
        {
            _addingPrinter = true;
            _noticeText.Text = "Windows 설정에서 \"장치 추가\"를 누르고 프린터를 고르세요. 이 창으로 돌아오면 목록에 나와요.";
            _notice.Visibility = Visibility.Visible;
        }
        else
        {
            _noticeText.Text = "Windows 설정을 열지 못했어요. 설정의 \"Bluetooth 및 장치 > 프린터 및 스캐너\"에서 등록해 주세요.";
            _notice.Visibility = Visibility.Visible;
        }
    }

    private async void ReloadPrinters()
    {
        var loaded = await Task.Run(Printers.Load);
        SetPrinters(loaded);
    }

    /// <summary>프린터 목록을 바꾼다. 새로 생긴 종이 프린터가 있으면 그것을 고르고, 고른 프린터가 사라졌으면 다시 고른다.</summary>
    public void SetPrinters(IReadOnlyList<PrinterInfo> printers)
    {
        var added = printers.FirstOrDefault(p => !p.IsVirtual && _printers.All(old => old.FullName != p.FullName));
        _printers = printers;
        var current = printers.FirstOrDefault(p => p.FullName == Printer?.FullName);
        if (added is not null)
        {
            _addingPrinter = false;
            SelectPrinter(added);
        }
        else if (current is null && Printers.Preferred(printers) is { } other) SelectPrinter(other);
        else
        {
            Printer = current;
            UpdatePrinterUi();
        }
    }

    private void UpdatePrinterUi()
    {
        // 단추에는 짧게 적고, 긴 이름은 메뉴와 풍선 도움말에서 보여 준다.
        _printerName.Text = Printer is null ? "프린터 없음" : Printer.SavesPdf ? "PDF 파일" : Printer.Name;
        _printerButton.ToolTip = Printer is null ? "인쇄할 프린터 고르기" : $"인쇄할 프린터 고르기 · 지금은 {Printer.Name}";
        _print.Content = Printer is { SavesPdf: true } ? "PDF로 저장" : "인쇄";
        if (_addingPrinter) return;
        // 종이에 찍는 프린터가 없으면 인쇄를 눌러도 파일로만 나온다. 눌러 보기 전에 알린다.
        if (_printers.Any(p => !p.IsVirtual))
        {
            _notice.Visibility = Visibility.Collapsed;
            return;
        }
        _noticeText.Text = _printers.Any(p => p.SavesPdf)
            ? "이 PC에 등록된 프린터가 없어서 지금은 PDF로만 저장돼요."
            : "이 PC에 등록된 프린터가 없어요.";
        _notice.Visibility = Visibility.Visible;
    }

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
        if (Printer is { } chosen && Printers.Find(chosen.FullName) is { } queue) dialog.PrintQueue = queue;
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
