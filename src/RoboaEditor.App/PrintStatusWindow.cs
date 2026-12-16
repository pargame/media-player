using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace RoboaEditor.App;

/// <summary>
/// 인쇄 현황 창. 프린터마다 지금 상태와 걸려 있는 인쇄(이름, 상태, 쪽 수, 보낸 시각)를 보여 주고, 고른 인쇄를 취소한다.
/// 떠 있는 동안 잠깐씩 다시 읽어 바뀐 것이 있을 때만 다시 그린다. 앱에 하나만 뜨고, 다른 일을 하면서 띄워 둘 수 있다.
/// </summary>
internal sealed class PrintStatusWindow : Window
{
    private static readonly TimeSpan RefreshEvery = TimeSpan.FromSeconds(2);
    private const string PrinterGlyph = "";
    private const string CancelGlyph = "";

    private static PrintStatusWindow? _open;

    private readonly StackPanel _list = new() { Margin = new Thickness(20, 6, 20, 16) };
    private readonly TextBlock _note = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
    private readonly TextBlock _message = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(14, 0, 0, 0) };
    private readonly DispatcherTimer _timer = new() { Interval = RefreshEvery };
    private bool _loading;
    private string? _shown;

    /// <summary>창을 띄운다. 이미 떠 있으면 그 창을 앞으로 가져온다.</summary>
    public static void Open(Window owner)
    {
        var focus = !Automation.AutomationTools.SuppressFocus;
        if (_open is { } open)
        {
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            if (focus) open.Activate();
            return;
        }
        _open = new PrintStatusWindow { Owner = owner, ShowActivated = focus };
        _open.Show();
    }

    private PrintStatusWindow()
    {
        Title = "인쇄 현황";
        Width = 560;
        Height = 460;
        MinWidth = 420;
        MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = (FontFamily)FindResource("TextFont");
        SetResourceReference(BackgroundProperty, "StageBrush");
        SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        SourceInitialized += (_, _) => Themes.ApplyTitleBar(this);

        _note.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        _note.Text = "인쇄 현황을 읽는 중이에요";
        _message.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

        var settings = new Button
        {
            Style = (Style)FindResource("SecondaryButton"),
            Content = "프린터 설정",
            ToolTip = "Windows의 프린터 및 스캐너 설정을 열어요",
        };
        settings.Click += (_, _) =>
        {
            if (!Printers.OpenSettings()) _message.Text = "Windows 설정을 열지 못했어요";
        };
        DockPanel.SetDock(settings, Dock.Left);
        var footer = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(16, 10, 16, 10),
            Child = new DockPanel { Children = { settings, _message } },
        };
        footer.SetResourceReference(Border.BackgroundProperty, "BarBrush");
        footer.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");
        DockPanel.SetDock(footer, Dock.Bottom);

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list, Focusable = false };
        Content = new DockPanel { Children = { footer, new Grid { Children = { scroll, _note } } } };

        _timer.Tick += (_, _) => Refresh();
        Loaded += (_, _) =>
        {
            Refresh();
            _timer.Start();
        };
        Closed += (_, _) =>
        {
            _timer.Stop();
            if (_open == this) _open = null;
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        };
    }

    private async void Refresh()
    {
        // 프린터가 답이 늦으면 다음 차례는 건너뛴다.
        if (_loading) return;
        _loading = true;
        try
        {
            var queues = await Task.Run(PrintQueues.Load);
            if (_open == this) Render(queues);
        }
        finally
        {
            _loading = false;
        }
    }

    private void Render(IReadOnlyList<PrinterQueue> queues)
    {
        var key = string.Join("\n", queues.Select(q => q.Key));
        if (key == _shown) return;
        _shown = key;
        _list.Children.Clear();
        _note.Text = queues.Count == 0 ? "등록된 프린터가 없어요" : "";
        foreach (var queue in queues)
        {
            _list.Children.Add(Header(queue));
            if (queue.Prints.Count == 0) _list.Children.Add(Faint("걸려 있는 인쇄가 없어요"));
            foreach (var print in queue.Prints) _list.Children.Add(Row(print));
        }
    }

    private UIElement Header(PrinterQueue queue)
    {
        var icon = new TextBlock
        {
            Text = PrinterGlyph,
            FontFamily = (FontFamily)FindResource("IconFont"),
            FontSize = 15,
            Margin = new Thickness(0, 1, 9, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var name = new TextBlock { Text = queue.Printer.Label, FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var state = new TextBlock
        {
            Text = queue.State ?? "준비됨",
            FontSize = 12,
            Margin = new Thickness(12, 2, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            FontWeight = queue.Problem ? FontWeights.SemiBold : FontWeights.Normal,
        };
        state.SetResourceReference(TextBlock.ForegroundProperty, queue.Problem ? "TextPrimaryBrush" : "TextSecondaryBrush");
        DockPanel.SetDock(icon, Dock.Left);
        DockPanel.SetDock(state, Dock.Right);
        return new DockPanel { Margin = new Thickness(0, 16, 0, 6), Children = { icon, state, name } };
    }

    private TextBlock Faint(string text)
    {
        var block = new TextBlock { Text = text, FontSize = 12, Margin = new Thickness(24, 2, 0, 4) };
        block.SetResourceReference(TextBlock.ForegroundProperty, "TextFaintBrush");
        return block;
    }

    private UIElement Row(QueuedPrint print)
    {
        var title = print.Name.Length > 0 ? print.Name : "이름 없는 문서";
        var cancel = new Button
        {
            Style = (Style)FindResource("IconButton"),
            Content = CancelGlyph,
            ToolTip = $"{title} 인쇄 취소",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        cancel.Click += (_, _) => Cancel(print, title);
        // 자리는 그대로 두어 줄 높이와 글 너비가 바뀌지 않게 한다.
        if (print.Cancelling) cancel.Visibility = Visibility.Hidden;
        DockPanel.SetDock(cancel, Dock.Right);

        var name = new TextBlock { Text = title, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
        var state = new TextBlock { Text = print.State, FontSize = 12, FontWeight = print.Problem ? FontWeights.SemiBold : FontWeights.Normal };
        state.SetResourceReference(TextBlock.ForegroundProperty, print.Problem ? "TextPrimaryBrush" : "TextSecondaryBrush");
        var detail = new TextBlock { Text = Detail(print), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        detail.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        DockPanel.SetDock(state, Dock.Left);
        var second = new DockPanel { Margin = new Thickness(0, 3, 0, 0), Children = { state, detail } };

        var row = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 9, 8, 9),
            Margin = new Thickness(24, 3, 0, 3),
            Child = new DockPanel { Children = { cancel, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, second } } } },
        };
        row.SetResourceReference(Border.BackgroundProperty, "ChipBrush");
        return row;
    }

    /// <summary>상태 뒤에 붙이는 쪽 수, 보낸 시각, 다른 사람이 보냈으면 그 이름.</summary>
    internal static string Detail(QueuedPrint print)
    {
        var parts = new List<string>();
        if (print.Pages > 0) parts.Add(print.Printed > 0 ? $"{print.Printed:N0} / {print.Pages:N0}쪽" : $"{print.Pages:N0}쪽");
        parts.Add(print.Submitted.Date == DateTime.Today ? $"{print.Submitted:t}" : $"{print.Submitted:M월 d일} {print.Submitted:t}");
        if (print.Owner.Length > 0 && !print.Owner.Equals(Environment.UserName, StringComparison.OrdinalIgnoreCase)) parts.Add(print.Owner);
        return string.Concat(parts.Select(p => "  ·  " + p));
    }

    private async void Cancel(QueuedPrint print, string title)
    {
        if (MessageBox.Show(this, $"\"{title}\" 인쇄를 취소할까요?", FileAssociations.DisplayName,
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        var cancelled = await Task.Run(() => PrintQueues.Cancel(print.Printer, print.Id));
        _message.Text = cancelled ? $"{title} 인쇄를 취소했어요" : "취소하지 못했어요. 이미 끝났거나 취소할 권한이 없어요";
        Refresh();
    }
}
