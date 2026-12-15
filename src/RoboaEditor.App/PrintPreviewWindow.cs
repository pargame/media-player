using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace RoboaEditor.App;

/// <summary>
/// 인쇄 미리보기이자 인쇄 창. 왼쪽에는 종이에 찍힐 모양을 한 쪽씩 보여 주고, 오른쪽에서 프린터·방향·색·매수·쪽 범위를 정한다.
/// [인쇄]를 누르면 정한 내용을 <see cref="Request"/>에 담고 닫힌다. 실제 인쇄는 부른 쪽이 하고, Windows 인쇄 창은 띄우지 않는다.
/// 종이에 찍는 프린터가 하나도 없으면 그렇다고 알리고, Windows 설정에서 프린터를 등록하게 이끈다.
/// </summary>
internal sealed class PrintPreviewWindow : Window
{
    private enum Range { All, Current, Custom }

    private readonly PrintJob _job;
    private readonly PageHost _host = new();
    private readonly Border _sheet;
    private readonly TextBlock _pageText = new() { VerticalAlignment = VerticalAlignment.Center, MinWidth = 72, TextAlignment = TextAlignment.Center, FontSize = 13 };
    private readonly TextBlock _note = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
    private readonly Button _previous;
    private readonly Button _next;
    private readonly ToggleButton _portrait;
    private readonly ToggleButton _landscape;
    private readonly ToggleButton _colorChip;
    private readonly ToggleButton _monoChip;
    private readonly ToggleButton _allChip;
    private readonly ToggleButton _currentChip;
    private readonly ToggleButton _customChip;
    private readonly TextBox _copiesBox;
    private readonly TextBox _rangeBox;
    private readonly TextBlock _rangeHint = new() { FontSize = 12, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _summary = new() { FontSize = 12, Margin = new Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap };
    private readonly Button _printerButton;
    private readonly TextBlock _printerName = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _print;
    private readonly Border _notice;
    private readonly TextBlock _noticeText = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 13, TextWrapping = TextWrapping.Wrap };
    private IReadOnlyList<PrinterInfo> _printers;
    private bool _addingPrinter;
    private bool _supportsColor;
    private bool _color;
    private Range _range = Range.All;
    private PrintPaper _paper;
    private PrintPages _pages;
    private int _version;

    public PrintPreviewWindow(PrintJob job, IReadOnlyList<PrinterInfo> printers, PrinterSetup setup)
    {
        _job = job;
        _printers = printers;
        Printer = Printers.Preferred(printers);
        _paper = setup.Paper;
        _supportsColor = _color = setup.Color;
        _pages = job.Layout(_paper);

        Title = $"인쇄 - {job.Name}";
        Width = 1080;
        Height = 820;
        MinWidth = 860;
        MinHeight = 600;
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
        var stage = new Grid { Background = Brushes.Transparent, Children = { new Viewbox { Margin = new Thickness(28), Child = _sheet }, _note } };

        _previous = IconButton("", "이전 쪽 (←, PageUp)", () => Show(Current - 1));
        _next = IconButton("", "다음 쪽 (→, PageDown)", () => Show(Current + 1));
        var pager = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(12, 6, 12, 6),
            Child = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Children = { _previous, _pageText, _next } },
        };
        pager.SetResourceReference(Border.BackgroundProperty, "BarBrush");
        pager.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");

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
            Padding = new Thickness(16, 9, 12, 9),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Children = { _noticeText, add } },
        };
        _notice.SetResourceReference(Border.BackgroundProperty, "BarBrush");
        _notice.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");

        var left = new DockPanel();
        DockPanel.SetDock(pager, Dock.Bottom);
        DockPanel.SetDock(_notice, Dock.Top);
        left.Children.Add(pager);
        left.Children.Add(_notice);
        left.Children.Add(stage);

        // 프린터 고르기: 누르면 등록된 프린터 목록과 "프린터 추가"가 메뉴로 뜬다.
        var chevron = Glyph("", 10, new Thickness(8, 1, 0, 0));
        DockPanel.SetDock(chevron, Dock.Right);
        var printerIcon = Glyph("", 14, new Thickness(0, 0, 8, 0));
        DockPanel.SetDock(printerIcon, Dock.Left);
        _printerButton = new Button
        {
            Style = (Style)FindResource("SecondaryButton"),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new DockPanel { Children = { printerIcon, chevron, _printerName } },
        };
        _printerButton.Click += (_, _) => BuildPrinterMenu().IsOpen = true;

        _portrait = Chip("세로", () => SetLandscape(false));
        _landscape = Chip("가로", () => SetLandscape(true));
        _colorChip = Chip("컬러", () => SetColor(true));
        _monoChip = Chip("흑백", () => SetColor(false));
        _allChip = Chip("전체", () => SetRange(Range.All));
        _currentChip = Chip("지금 쪽", () => SetRange(Range.Current));
        _customChip = Chip("범위", () => SetRange(Range.Custom));

        _copiesBox = new TextBox
        {
            Style = (Style)FindResource("TableBarBox"),
            Text = "1",
            Width = 56,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxLength = 2,
            ToolTip = $"1부터 {Printing.MaxCopies}까지",
        };
        _copiesBox.PreviewTextInput += (_, e) => e.Handled = !e.Text.All(char.IsAsciiDigit);
        _copiesBox.TextChanged += (_, _) => UpdateSummary();
        _copiesBox.LostKeyboardFocus += (_, _) => _copiesBox.Text = Copies.ToString();
        var copies = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                IconButton("", "한 부 줄이기", () => _copiesBox.Text = Math.Max(1, Copies - 1).ToString()),
                _copiesBox,
                IconButton("", "한 부 늘리기", () => _copiesBox.Text = Math.Min(Printing.MaxCopies, Copies + 1).ToString()),
            },
        };

        _rangeBox = new TextBox
        {
            Style = (Style)FindResource("TableBarBox"),
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed,
            ToolTip = "찍을 쪽을 쉼표와 줄표로 적어요. 예: 1-3, 5",
        };
        _rangeBox.TextChanged += (_, _) => UpdateSummary();
        _rangeHint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        _summary.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

        _print = new Button { Style = (Style)FindResource("AccentButton"), ToolTip = "정한 대로 바로 인쇄 (Enter)" };
        _print.Click += (_, _) => Print();
        var cancel = new Button { Style = (Style)FindResource("SecondaryButton"), Content = "닫기", Margin = new Thickness(0, 8, 0, 0) };
        cancel.Click += (_, _) => Close();

        var options = new StackPanel
        {
            Children =
            {
                Label("프린터"), _printerButton,
                Label("방향"), Row(_portrait, _landscape),
                Label("색"), Row(_colorChip, _monoChip),
                Label("매수"), copies,
                Label("쪽"), Row(_allChip, _currentChip, _customChip), _rangeBox, _rangeHint,
            },
        };
        var actions = new StackPanel { Children = { _summary, _print, cancel } };
        var side = new DockPanel { Margin = new Thickness(18, 6, 18, 18) };
        DockPanel.SetDock(actions, Dock.Bottom);
        side.Children.Add(actions);
        side.Children.Add(options);
        var panel = new Border { BorderThickness = new Thickness(1, 0, 0, 0), Child = side };
        panel.SetResourceReference(Border.BackgroundProperty, "BarBrush");
        panel.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");

        var root = new Grid { ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = new GridLength(300) } } };
        Grid.SetColumn(panel, 1);
        root.Children.Add(left);
        root.Children.Add(panel);
        Content = root;

        // 프린터를 등록하러 Windows 설정에 다녀오면 목록을 다시 읽는다.
        Activated += (_, _) =>
        {
            if (_addingPrinter) ReloadPrinters();
        };
        PreviewKeyDown += OnKey;
        stage.MouseWheel += (_, e) => Show(Current + (e.Delta < 0 ? 1 : -1));
        UpdatePrinterUi();
        Show(0);
    }

    /// <summary>지금 보고 있는 쪽(0부터).</summary>
    public int Current { get; private set; }

    public PrintPaper Paper => _paper;

    /// <summary>지금 고른 프린터. 등록된 프린터가 하나도 없으면 null이다.</summary>
    public PrinterInfo? Printer { get; private set; }

    /// <summary>사용자가 [인쇄]를 눌러 정한 내용. 그냥 닫았으면 null이다.</summary>
    public PrintRequest? Request { get; private set; }

    private int Copies => int.TryParse(_copiesBox.Text, out var copies) ? Math.Clamp(copies, 1, Printing.MaxCopies) : 1;

    /// <summary>지금 정한 쪽 범위의 쪽 번호들(0부터). 범위를 잘못 적었으면 null이다.</summary>
    private IReadOnlyList<int>? ChosenPages => _range switch
    {
        Range.Current => _pages.Count == 0 ? [] : [Current],
        Range.Custom => Printing.ParsePages(_rangeBox.Text, _pages.Count),
        _ => Enumerable.Range(0, _pages.Count).ToList(),
    };

    private TextBlock Label(string text)
    {
        var label = new TextBlock { Text = text, FontSize = 12, Margin = new Thickness(0, 16, 0, 7) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        return label;
    }

    private static StackPanel Row(params UIElement[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var child in children) row.Children.Add(child);
        return row;
    }

    private TextBlock Glyph(string glyph, double size, Thickness margin) => new()
    {
        Text = glyph,
        FontFamily = (FontFamily)FindResource("IconFont"),
        FontSize = size,
        Margin = margin,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private Button IconButton(string glyph, string tip, Action action)
    {
        var button = new Button { Style = (Style)FindResource("IconButton"), Content = glyph, ToolTip = tip };
        button.Click += (_, _) => action();
        return button;
    }

    private ToggleButton Chip(string text, Action action)
    {
        var chip = new ToggleButton { Style = (Style)FindResource("ChipToggle"), Content = text, Margin = new Thickness(0, 0, 6, 0) };
        chip.Click += (_, _) => action();
        return chip;
    }

    private ContextMenu BuildPrinterMenu()
    {
        var menu = new ContextMenu { PlacementTarget = _printerButton, Placement = PlacementMode.Bottom };
        foreach (var printer in _printers)
        {
            var mark = Glyph(printer == Printer ? "" : "", 13, default);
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
        var setup = await Task.Run(() => Printers.Setup(printer.FullName));
        if (Printer != printer) return;
        _supportsColor = setup.Color;
        if (!_supportsColor) _color = false;
        _paper = setup.Paper.IsLandscape == _paper.IsLandscape ? setup.Paper : setup.Paper.Turned();
        _pages = _job.Layout(_paper);
        Show(Current);
    }

    private void AddPrinter()
    {
        _addingPrinter = Printers.OpenSettings();
        _noticeText.Text = _addingPrinter
            ? "Windows 설정에서 \"장치 추가\"를 누르고 프린터를 고르세요. 이 창으로 돌아오면 목록에 나와요."
            : "Windows 설정을 열지 못했어요. 설정의 \"Bluetooth 및 장치 > 프린터 및 스캐너\"에서 등록해 주세요.";
        _notice.Visibility = Visibility.Visible;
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
        _printerName.Text = Printer is null ? "프린터 없음" : Printer.SavesPdf ? "PDF 파일로 저장" : Printer.Name;
        _printerButton.ToolTip = Printer is null ? "인쇄할 프린터 고르기" : $"인쇄할 프린터 고르기 · 지금은 {Printer.Name}";
        _print.Content = Printer is { SavesPdf: true } ? "PDF로 저장" : "인쇄";
        UpdateSummary();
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

    private void SetLandscape(bool landscape)
    {
        if (_paper.IsLandscape != landscape)
        {
            _paper = _paper.Turned();
            _pages = _job.Layout(_paper);
        }
        Show(Current);
    }

    private void SetColor(bool color)
    {
        _color = color && _supportsColor;
        UpdateOptions();
    }

    private void SetRange(Range range)
    {
        _range = range;
        UpdateOptions();
        if (range == Range.Custom)
        {
            _rangeBox.Focus();
            _rangeBox.SelectAll();
        }
    }

    private void UpdateOptions()
    {
        _portrait.IsChecked = !_paper.IsLandscape;
        _landscape.IsChecked = _paper.IsLandscape;
        _colorChip.IsChecked = _color;
        _monoChip.IsChecked = !_color;
        _colorChip.IsEnabled = _supportsColor;
        _allChip.IsChecked = _range == Range.All;
        _currentChip.IsChecked = _range == Range.Current;
        _customChip.IsChecked = _range == Range.Custom;
        _rangeBox.Visibility = _range == Range.Custom ? Visibility.Visible : Visibility.Collapsed;
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        var pages = ChosenPages;
        _rangeHint.Visibility = _range == Range.Custom ? Visibility.Visible : Visibility.Collapsed;
        _rangeHint.Text = pages is null && _rangeBox.Text.Trim().Length > 0
            ? $"1부터 {_pages.Count:N0}까지의 쪽을 1-3, 5처럼 적어 주세요"
            : "예: 1-3, 5";
        _print.IsEnabled = pages is { Count: > 0 } && Printer is not null;
        _summary.Text = Printer is null ? "프린터를 먼저 등록해 주세요"
            : pages is not { Count: > 0 } ? ""
            : Printer.SavesPdf ? $"{pages.Count:N0}쪽을 PDF 파일로 저장해요"
            : Copies > 1 ? $"{pages.Count:N0}쪽 × {Copies}부, 모두 {pages.Count * Copies:N0}장을 인쇄해요"
            : $"{pages.Count:N0}쪽을 인쇄해요";
    }

    private async void Show(int index)
    {
        var count = _pages.Count;
        Current = Math.Clamp(index, 0, Math.Max(0, count - 1));
        var version = ++_version;
        UpdateOptions();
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

    /// <summary>정한 내용을 담고 닫는다. 쪽 범위를 잘못 적었으면 닫지 않고 그 칸으로 보낸다.</summary>
    public void Print()
    {
        if (Printer is null) return;
        if (ChosenPages is not { Count: > 0 } pages)
        {
            if (_range == Range.Custom) _rangeBox.Focus();
            return;
        }
        Request = new PrintRequest(Printer.FullName, _paper, Copies, _color, pages);
        Close();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        // 매수나 쪽 범위를 적는 중에는 방향키와 Home·End가 그 칸에서 움직여야 한다.
        var typing = e.OriginalSource is TextBox;
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.Enter: Print(); break;
            case Key.P when Keyboard.Modifiers.HasFlag(ModifierKeys.Control): Print(); break;
            case Key.Left or Key.Up or Key.PageUp when !typing: Show(Current - 1); break;
            case Key.Right or Key.Down or Key.PageDown when !typing: Show(Current + 1); break;
            case Key.Home when !typing: Show(0); break;
            case Key.End when !typing: Show(_pages.Count - 1); break;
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
