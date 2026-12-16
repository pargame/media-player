using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RoboaEditor.App.Automation;

namespace RoboaEditor.App.Agent;

/// <summary>
/// 창 오른쪽에 여는 AI 채팅. 사용자가 말하면 Claude가 이 앱의 도구로 지금 창의 파일을 읽고 고친다.
/// 대화는 창마다 따로 두고, 창을 닫거나 [새 대화]를 누를 때까지 이어진다. 처음에 키가 없으면 키부터 받는다.
/// </summary>
internal sealed class ChatPanel : Border, IAgentView
{
    private const string KeyPage = "https://platform.claude.com/settings/keys";
    private const string SendGlyph = "";
    private const string StopGlyph = "";

    private readonly StackPanel _messages = new() { Margin = new Thickness(14, 10, 14, 10) };
    private readonly ScrollViewer _scroll;
    private readonly TextBox _input;
    private readonly Button _send;
    private readonly Border _keyPrompt;
    private readonly DockPanel _chat;
    private readonly PasswordBox _keyBox = new() { FontSize = 13, Padding = new Thickness(6, 5, 6, 5) };
    private readonly TextBlock _keyNote = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock _thinking = new() { Text = "생각하는 중…", FontSize = 12, Margin = new Thickness(2, 6, 0, 6) };
    private AgentConversation _conversation = new();
    private CancellationTokenSource? _running;

    public event Action? CloseRequested;

    public ChatPanel()
    {
        Width = 380;
        BorderThickness = new Thickness(1, 0, 0, 0);
        SetResourceReference(BackgroundProperty, "BarBrush");
        SetResourceReference(BorderBrushProperty, "DividerBrush");
        _thinking.SetResourceReference(TextBlock.ForegroundProperty, "TextFaintBrush");
        _keyNote.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

        var header = new DockPanel { Margin = new Thickness(14, 8, 6, 8) };
        var close = IconButton("", "AI 채팅 닫기", () => CloseRequested?.Invoke());
        var fresh = IconButton("", "새 대화", NewConversation);
        var key = IconButton("", "API 키 바꾸기", () => ShowKeyPrompt(true));
        foreach (var button in new[] { close, key, fresh }) DockPanel.SetDock(button, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(key);
        header.Children.Add(fresh);
        header.Children.Add(new TextBlock { Text = "AI 채팅", FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(header, Dock.Top);

        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _messages, Focusable = false };
        _input = new TextBox
        {
            Style = (Style)FindResource("TextEditor"),
            FontSize = 14,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 160,
            MinHeight = 22,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "AI에게 할 말 (Enter로 보내고 Shift+Enter로 줄 바꿈)",
        };
        _input.PreviewKeyDown += OnInputKeyDown;
        _send = IconButton(SendGlyph, "보내기", OnSendClick);
        _send.VerticalAlignment = VerticalAlignment.Bottom;
        DockPanel.SetDock(_send, Dock.Right);
        var inputFrame = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 4, 2, 4),
            Margin = new Thickness(12, 4, 12, 12),
            Child = new DockPanel { Children = { _send, _input } },
        };
        inputFrame.SetResourceReference(Border.BackgroundProperty, "ChipBrush");
        inputFrame.SetResourceReference(Border.BorderBrushProperty, "ChipBorderBrush");
        DockPanel.SetDock(inputFrame, Dock.Bottom);
        _chat = new DockPanel { Children = { inputFrame, _scroll } };

        _keyPrompt = BuildKeyPrompt();
        Child = new DockPanel { Children = { header, new Grid { Children = { _chat, _keyPrompt } } } };
        ShowKeyPrompt(!AgentKey.IsConfigured);
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) Dispatcher.BeginInvoke(FocusInput);
        };
    }

    /// <summary>이 채팅 창 안의 요소인지. 창이 받은 키를 탭에 넘기지 않을 때 쓴다.</summary>
    public bool Contains(object? element) => element is DependencyObject node && IsAncestorOf(node);

    public void FocusInput()
    {
        if (Automation.AutomationTools.SuppressFocus) return;
        if (_keyPrompt.Visibility == Visibility.Visible) _keyBox.Focus();
        else _input.Focus();
    }

    /// <summary>대화가 도는 중이면 멈춘다(창을 닫을 때).</summary>
    public void Stop() => _running?.Cancel();

    private Border BuildKeyPrompt()
    {
        var intro = new TextBlock
        {
            Text = "Claude API 키를 넣으면 이 창에서 AI에게 문서를 읽고 고치는 일을 맡길 수 있어요. 키는 이 PC의 이 Windows 사용자만 풀 수 있게 암호화해서 저장해요.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
            Margin = new Thickness(0, 0, 0, 12),
        };
        var connect = new Button { Style = (Style)FindResource("AccentButton"), Content = "연결", Padding = new Thickness(22, 8, 22, 8), Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        connect.Click += async (_, _) => await ConnectAsync(connect);
        _keyBox.ToolTip = "Claude API 키";
        _keyBox.SetResourceReference(Control.BackgroundProperty, "ChipBrush");
        _keyBox.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        _keyBox.SetResourceReference(Control.BorderBrushProperty, "ChipBorderBrush");
        _keyBox.SetResourceReference(PasswordBox.CaretBrushProperty, "TextPrimaryBrush");
        _keyBox.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            await ConnectAsync(connect);
        };
        var link = new TextBlock { FontSize = 12, Margin = new Thickness(0, 14, 0, 0), Cursor = Cursors.Hand, TextDecorations = TextDecorations.Underline, Text = "키 만들기 (Claude Console)" };
        link.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        link.MouseLeftButtonUp += (_, _) => Process.Start(new ProcessStartInfo(KeyPage) { UseShellExecute = true });
        var forget = new Button { Style = (Style)FindResource("TextButton"), Content = "저장한 키 지우기", Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Height = 30 };
        forget.Click += (_, _) =>
        {
            AgentKey.Forget();
            _keyNote.Text = AgentKey.FromEnvironment ? "저장한 키를 지웠어요. 환경 변수 ANTHROPIC_API_KEY의 키는 계속 쓰여요." : "저장한 키를 지웠어요.";
        };
        var cancel = new Button { Style = (Style)FindResource("TextButton"), Content = "닫기", Margin = new Thickness(8, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Height = 30 };
        cancel.Click += (_, _) =>
        {
            if (AgentKey.IsConfigured) ShowKeyPrompt(false);
        };
        var panel = new Border
        {
            Padding = new Thickness(18, 10, 18, 18),
            Child = new StackPanel
            {
                Children = { intro, _keyBox, connect, _keyNote, link, new StackPanel { Orientation = Orientation.Horizontal, Children = { forget, cancel } } },
            },
        };
        panel.SetResourceReference(Border.BackgroundProperty, "BarBrush");
        return panel;
    }

    private void ShowKeyPrompt(bool show)
    {
        _keyPrompt.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        _chat.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        _keyBox.Clear();
        _keyNote.Text = show && AgentKey.Stored is not null ? "지금 저장된 키가 있어요. 새 키를 넣으면 바꿔요." : "";
        FocusInput();
    }

    private async Task ConnectAsync(Button connect)
    {
        var key = _keyBox.Password.Trim();
        if (key.Length == 0)
        {
            _keyNote.Text = "키를 넣어 주세요.";
            return;
        }
        connect.IsEnabled = false;
        _keyNote.Text = "키를 확인하는 중이에요…";
        try
        {
            // 모델 목록 읽기는 토큰을 쓰지 않으므로 키가 맞는지만 본다.
            await AgentKey.CreateClient(key).Models.List();
            if (!AgentKey.Save(key))
            {
                _keyNote.Text = "키는 맞지만 저장하지 못했어요. 설정 폴더에 쓸 수 있는지 확인해 주세요.";
                return;
            }
            ShowKeyPrompt(false);
            AddNotice("연결했어요. 무엇을 할지 말해 주세요.", false);
        }
        catch (Exception ex) when (AgentConversation.Explain(ex) is { } reason)
        {
            _keyNote.Text = reason;
        }
        finally
        {
            connect.IsEnabled = true;
        }
    }

    private void NewConversation()
    {
        _running?.Cancel();
        _conversation = new AgentConversation();
        _messages.Children.Clear();
        FocusInput();
    }

    private void OnInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
        e.Handled = true;
        if (_running is null) OnSendClick();
    }

    private async void OnSendClick()
    {
        if (_running is not null)
        {
            _running.Cancel();
            return;
        }
        var text = _input.Text.Trim();
        if (text.Length == 0) return;
        _input.Clear();
        AddBubble(text);
        using var running = _running = new CancellationTokenSource();
        _send.Content = StopGlyph;
        _send.ToolTip = "멈추기";
        _messages.Children.Add(_thinking);
        ScrollToEnd();
        try
        {
            await _conversation.SendAsync(text, this, running.Token);
        }
        catch (OperationCanceledException)
        {
            AddNotice("멈췄어요.", false);
        }
        catch (Exception ex) when (AgentConversation.Explain(ex) is { } reason)
        {
            AddNotice(reason, true);
            if (ex is Anthropic.Exceptions.AnthropicUnauthorizedException)
            {
                ShowKeyPrompt(true);
                _keyNote.Text = reason;
            }
        }
        finally
        {
            _messages.Children.Remove(_thinking);
            _running = null;
            _send.Content = SendGlyph;
            _send.ToolTip = "보내기";
            FocusInput();
        }
    }

    void IAgentView.ShowReply(string text) => Dispatcher.BeginInvoke(() => AddReply(text));

    void IAgentView.ShowToolUse(string text) => Dispatcher.BeginInvoke(() => AddActivity(text));

    void IAgentView.ShowNotice(string text, bool problem) => Dispatcher.BeginInvoke(() => AddNotice(text, problem));

    private void AddBubble(string text)
    {
        var bubble = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(40, 8, 0, 4),
            HorizontalAlignment = HorizontalAlignment.Right,
            Child = Selectable(text),
        };
        bubble.SetResourceReference(Border.BackgroundProperty, "ChipBrush");
        Append(bubble);
    }

    private void AddReply(string text)
    {
        var reply = Selectable(text);
        reply.Margin = new Thickness(0, 6, 0, 4);
        Append(reply);
    }

    private void AddActivity(string text)
    {
        var line = new TextBlock { Text = "· " + text, FontSize = 12, Margin = new Thickness(2, 2, 0, 2), TextTrimming = TextTrimming.CharacterEllipsis };
        line.SetResourceReference(TextBlock.ForegroundProperty, "TextFaintBrush");
        Append(line);
    }

    private void AddNotice(string text, bool problem)
    {
        var line = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 6, 0, 6), FontWeight = problem ? FontWeights.SemiBold : FontWeights.Normal };
        line.SetResourceReference(TextBlock.ForegroundProperty, problem ? "TextPrimaryBrush" : "TextSecondaryBrush");
        Append(line);
    }

    // 생각하는 중 표시는 늘 맨 아래에 둔다.
    private void Append(UIElement element)
    {
        var at = _messages.Children.IndexOf(_thinking);
        if (at >= 0) _messages.Children.Insert(at, element);
        else _messages.Children.Add(element);
        ScrollToEnd();
    }

    private void ScrollToEnd() => Dispatcher.BeginInvoke(_scroll.ScrollToEnd, System.Windows.Threading.DispatcherPriority.Background);

    /// <summary>복사할 수 있게 읽기 전용 입력 칸으로 보여 준다.</summary>
    private TextBox Selectable(string text) => new()
    {
        Style = (Style)FindResource("TextEditor"),
        Text = text,
        IsReadOnly = true,
        TextWrapping = TextWrapping.Wrap,
        FontSize = 14,
        Padding = new Thickness(0),
        IsTabStop = false,
    };

    private Button IconButton(string glyph, string tip, Action action)
    {
        var button = new Button { Style = (Style)FindResource("IconButton"), Content = glyph, ToolTip = tip, FontSize = 14, Width = 32, Height = 32 };
        button.Click += (_, _) => action();
        return button;
    }
}
