using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RoboaEditor.App.Automation;

namespace RoboaEditor.App.Agent;

/// <summary>
/// 창 오른쪽에 여는 AI 채팅. 사용자가 말하면 Claude가 이 앱의 도구로 지금 창의 파일을 읽고 고친다.
/// 대화는 창마다 따로 두고, 창을 닫거나 [새 대화]를 누를 때까지 이어진다. 로그인하지 않았으면 회사 구글 로그인부터 받는다.
/// </summary>
internal sealed class ChatPanel : Border, IAgentView
{
    private const string SendGlyph = "";
    private const string StopGlyph = "";

    private readonly StackPanel _messages = new() { Margin = new Thickness(14, 10, 14, 10) };
    private readonly ScrollViewer _scroll;
    private readonly TextBox _input;
    private readonly Button _send;
    private readonly Border _accountPage;
    private readonly DockPanel _chat;
    private readonly TextBlock _accountIntro = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) };
    private readonly Button _accountAction = new() { Padding = new Thickness(18, 8, 18, 8) };
    private readonly Button _accountBack = new() { Content = "대화로 돌아가기", Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBlock _accountNote = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
    private readonly TextBlock _thinking = new() { Text = "생각하는 중…", FontSize = 12, Margin = new Thickness(2, 6, 0, 6) };
    private AgentConversation _conversation = new();
    private CancellationTokenSource? _running;
    private CancellationTokenSource? _signingIn;

    public event Action? CloseRequested;

    /// <summary>입력 칸에서 Esc를 눌러 문서로 돌아가려 할 때.</summary>
    public event Action? LeaveRequested;

    public ChatPanel()
    {
        Width = 380;
        BorderThickness = new Thickness(1, 0, 0, 0);
        SetResourceReference(BackgroundProperty, "BarBrush");
        SetResourceReference(BorderBrushProperty, "DividerBrush");
        _thinking.SetResourceReference(TextBlock.ForegroundProperty, "TextFaintBrush");
        _accountAction.Style = (Style)FindResource("AccentButton");
        _accountBack.Style = (Style)FindResource("TextButton");
        _accountNote.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

        var header = new DockPanel { Margin = new Thickness(14, 8, 6, 8) };
        var close = IconButton("", "AI 채팅 닫기", () => CloseRequested?.Invoke());
        var fresh = IconButton("", "새 대화", NewConversation);
        var account = IconButton("", "계정", () => ShowAccount(!AccountOpen));
        foreach (var button in new[] { close, account, fresh }) DockPanel.SetDock(button, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(account);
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
            ToolTip = "AI에게 할 말 (Enter로 보내고 Shift+Enter로 줄 바꿈, Esc로 문서로 돌아가기)",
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

        _accountPage = BuildAccountPage();
        Child = new DockPanel { Children = { header, new Grid { Children = { _chat, _accountPage } } } };
        ShowAccount(false);
        AgentAccount.Changed += OnAccountChanged;
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) Dispatcher.BeginInvoke(FocusInput);
        };
    }

    /// <summary>이 채팅 창 안의 요소인지. 창이 받은 키를 탭에 넘기지 않을 때 쓴다.</summary>
    public bool Contains(object? element) => element is Visual node && (node == this || IsAncestorOf(node));

    public void FocusInput()
    {
        if (Automation.AutomationTools.SuppressFocus) return;
        if (!AccountOpen) _input.Focus();
    }

    /// <summary>창을 닫을 때 부른다. 대화나 로그인이 도는 중이면 멈춘다.</summary>
    public void Stop()
    {
        // 정적 이벤트가 닫은 창을 붙들지 않게 한다.
        AgentAccount.Changed -= OnAccountChanged;
        _running?.Cancel();
        _signingIn?.Cancel();
    }

    private bool AccountOpen => _accountPage.Visibility == Visibility.Visible;

    private Border BuildAccountPage()
    {
        _accountAction.Click += async (_, _) => await OnAccountActionAsync();
        _accountBack.Click += (_, _) => ShowAccount(false);
        var panel = new Border
        {
            Padding = new Thickness(18, 10, 18, 18),
            Child = new StackPanel { Children = { _accountIntro, new StackPanel { Orientation = Orientation.Horizontal, Children = { _accountAction, _accountBack } }, _accountNote } },
        };
        panel.SetResourceReference(Border.BackgroundProperty, "BarBrush");
        return panel;
    }

    /// <summary>계정 화면(로그인·로그아웃)과 대화 화면을 바꾼다. 로그인하지 않았으면 늘 계정 화면이다.</summary>
    private void ShowAccount(bool show, string note = "")
    {
        var signedIn = AgentAccount.IsSignedIn;
        show |= !signedIn;
        _accountPage.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        _chat.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        _accountIntro.Text = signedIn
            ? $"{AgentAccount.Email} 계정으로 로그인되어 있어요."
            : "회사 구글 계정으로 로그인하면 이 창에서 AI에게 문서와 사진을 읽고 고치는 일을 맡길 수 있어요.";
        _accountAction.Content = _signingIn is not null ? "취소" : signedIn ? "로그아웃" : "회사 구글 계정으로 로그인";
        _accountBack.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
        _accountNote.Text = note;
        if (show && signedIn) _ = ShowUsageAsync();
        FocusInput();
    }

    private async Task ShowUsageAsync()
    {
        if (await AgentAccount.ReadUsageAsync() is { } usage && AgentAccount.IsSignedIn && _accountNote.Text.Length == 0)
            _accountNote.Text = $"오늘 {usage.Questions}번 물었어요. 하루에 {usage.Limit}번까지 물을 수 있어요.";
    }

    private async Task OnAccountActionAsync()
    {
        if (_signingIn is not null)
        {
            _signingIn.Cancel();
            return;
        }
        if (AgentAccount.IsSignedIn)
        {
            _running?.Cancel();
            await AgentAccount.SignOutAsync();
            return;
        }
        using var signingIn = _signingIn = new CancellationTokenSource();
        ShowAccount(true, "브라우저에서 회사 구글 계정으로 로그인해 주세요. 끝나면 여기가 저절로 바뀌어요.");
        var note = "";
        try
        {
            await AgentAccount.SignInAsync(signingIn.Token);
        }
        catch (OperationCanceledException)
        {
            // 사용자가 그만뒀다.
        }
        catch (SignInException ex)
        {
            note = ex.Message;
        }
        _signingIn = null;
        ShowAccount(false, note);
        if (!AgentAccount.IsSignedIn) return;
        AddNotice(note.Length > 0 ? note : "로그인했어요. 무엇을 할지 말해 주세요.", note.Length > 0);
        // 브라우저에 가 있던 사용자를 이 창으로 데려온다.
        if (!AutomationTools.SuppressFocus) Window.GetWindow(this)?.Activate();
    }

    // 이어서 안내 글을 넣는 쪽이 있으므로 미루지 않고 바로 바꾼다.
    private void OnAccountChanged() => Dispatcher.Invoke(() =>
    {
        if (_signingIn is null) ShowAccount(false);
    });

    private void NewConversation()
    {
        _running?.Cancel();
        _conversation = new AgentConversation();
        _messages.Children.Clear();
        FocusInput();
    }

    private void OnInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            LeaveRequested?.Invoke();
            return;
        }
        if (e.Key != Key.Enter || KeyModifiers.Current.HasFlag(ModifierKeys.Shift)) return;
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
                AgentAccount.Forget();
                ShowAccount(true, reason);
            }
        }
        finally
        {
            _messages.Children.Remove(_thinking);
            _running = null;
            _send.Content = SendGlyph;
            _send.ToolTip = "보내기";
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
