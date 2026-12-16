using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace RoboaEditor.App;

/// <summary>
/// 앱 창. 파일마다 탭(ViewerPane) 하나를 두고, 탭 줄·전체 화면·키 넘겨주기·닫을 때 묻기처럼 창이 할 일만 맡는다.
/// 창은 여러 개일 수 있고 모두 한 프로세스에서 돈다.
/// </summary>
public partial class MainWindow : Window
{
    private const string CloseGlyph = "";
    private const string MaximizeGlyph = "\uE922";
    private const string RestoreGlyph = "\uE923";
    // 탭이 넘쳐도 창을 끌 수 있게 비워 두는 제목 줄 너비.
    private const double DragSpace = 64;
    private const string EmptyTabName = "새 탭";
    private const double TabMaxWidth = 240;

    private static readonly string WindowTitle = $"{FileAssociations.DisplayName} {AppInfo.Version}";
    // 가장 최근에 쓴 창. 밖에서 파일을 열라고 하면 여기에 연다.
    private static MainWindow? _lastActive;
    private Agent.ChatPanel? _chat;

    private sealed record Tab(ViewerPane Pane, Border Header, TextBlock Name);

    private readonly PluginHost _plugins;
    private readonly List<Tab> _tabs = [];
    private Tab? _active;
    private bool _fullscreen;
    private WindowState _restoreState;
    private bool _closeConfirmed;
    private WindowChrome? _chrome;
    // 최대화 단추 위에 마우스가 있는지, 그 위에서 눌렀는지. 이 단추는 Windows가 마우스를 받으므로 앱이 따로 기억한다.
    private bool _maxHover;
    // 메뉴가 마지막으로 닫힌 때(Environment.TickCount64). 메뉴 단추를 눌러 닫은 바로 그 클릭으로 다시 열리지 않게 쓴다.
    private long _menuClosedAt;
    private const int MenuReopenGuardMs = 300;
    private bool _maxPressed;

    /// <summary>업데이트하려고 끝내는 중이면 true. 저장할지는 이미 물었으므로 닫을 때 다시 묻지 않는다.</summary>
    public static bool ClosingForUpdate { get; set; }

    private static IEnumerable<MainWindow> All => Application.Current.Windows.OfType<MainWindow>();

    public ViewerPane ActivePane => _active!.Pane;

    /// <summary>
    /// 앱을 켤 때 앞에 있던 창(파일을 연 탐색기 등). 정해 두면 마우스가 있는 모니터 대신 그 창이 있는 모니터 가운데에 뜬다.
    /// 이 앱의 창이면(업데이트 안내 창 등) 쓰지 않는다.
    /// </summary>
    public IntPtr OpenedFrom { get; init; }
    public IEnumerable<ViewerPane> PanesInOrder => _tabs.Select(t => t.Pane);

    /// <param name="plugins">앱이 불러 둔 플러그인. 탭마다 Fork해서 쓴다.</param>
    /// <param name="paths">탭으로 열 파일들. 없으면 빈 탭 하나로 시작한다.</param>
    public MainWindow(PluginHost plugins, IReadOnlyList<string> paths)
    {
        Themes.EnsureApplied();
        InitializeComponent();
        RestoreSize();
        _plugins = plugins;
        var files = paths.Select(FullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (files.Count == 0) AddTab((string?)null);
        else foreach (var file in files) AddTab(file);
    }

    private MainWindow(PluginHost plugins, ViewerPane pane)
    {
        Themes.EnsureApplied();
        InitializeComponent();
        _plugins = plugins;
        AddTab(pane);
    }

    private void AddTab(string? path) => AddTab(new ViewerPane(_plugins.Fork(), path));

    private void AddTab(ViewerPane pane)
    {
        var name = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
        var close = new Button
        {
            Style = (Style)FindResource("IconButton"),
            Content = CloseGlyph,
            FontSize = 9,
            Width = 22,
            Height = 22,
            Margin = new Thickness(8, 0, 0, 0),
            ToolTip = "탭 닫기 (Ctrl+W)",
        };
        var row = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(close, Dock.Right);
        row.Children.Add(close);
        row.Children.Add(name);
        var header = new Border
        {
            Child = row,
            MaxWidth = TabMaxWidth,
            Padding = new Thickness(14, 6, 6, 7),
            Margin = new Thickness(0, 0, 2, 0),
            CornerRadius = new CornerRadius(9, 9, 0, 0),
            Cursor = Cursors.Hand,
        };
        var tab = new Tab(pane, header, name);

        close.Click += (_, _) => CloseTab(tab);
        header.MouseLeftButtonDown += (_, _) => Select(tab);
        header.MouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle) return;
            e.Handled = true;
            CloseTab(tab);
        };
        header.MouseEnter += (_, _) => StyleHeader(tab);
        header.MouseLeave += (_, _) => StyleHeader(tab);
        header.ContextMenu = new ContextMenu();
        header.ContextMenuOpening += (_, _) => FillTabMenu(tab);
        pane.HeaderChanged += OnPaneHeaderChanged;

        pane.Visibility = Visibility.Collapsed;
        pane.ApplyFullscreen(_fullscreen);
        _tabs.Add(tab);
        TabStrip.Children.Add(header);
        Panes.Children.Add(pane);
        UpdateHeader(tab);
        Select(tab);
    }

    private void FillTabMenu(Tab tab)
    {
        var menu = tab.Header.ContextMenu!;
        menu.Items.Clear();
        MenuItem Item(string text, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = text, IsEnabled = enabled };
            item.Click += (_, _) => action();
            return item;
        }
        menu.Items.Add(Item("새 탭", NewTab));
        menu.Items.Add(Item("새 창으로 옮기기", () => MoveToNewWindow(tab), _tabs.Count > 1));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("탭 닫기", () => CloseTab(tab)));
        menu.Items.Add(Item("다른 탭 닫기", () =>
        {
            foreach (var other in _tabs.Where(t => t != tab).ToList())
                if (!CloseTab(other)) break;
        }, _tabs.Count > 1));
    }

    private void OnPaneHeaderChanged(object? sender, EventArgs e)
    {
        if (_tabs.FirstOrDefault(t => t.Pane == sender) is { } tab) UpdateHeader(tab);
    }

    private void UpdateHeader(Tab tab)
    {
        tab.Name.Text = tab.Pane.Header ?? EmptyTabName;
        tab.Header.ToolTip = tab.Pane.FilePath;
        if (tab == _active) Title = tab.Pane.Header is { } header ? $"{header} - {WindowTitle}" : WindowTitle;
    }

    private void StyleHeader(Tab tab)
    {
        var selected = tab == _active;
        if (selected) tab.Header.SetResourceReference(Border.BackgroundProperty, "StageBrush");
        else if (tab.Header.IsMouseOver) tab.Header.SetResourceReference(Border.BackgroundProperty, "HoverBrush");
        else tab.Header.Background = Brushes.Transparent;
        tab.Name.SetResourceReference(TextBlock.ForegroundProperty, selected ? "TextPrimaryBrush" : "TextSecondaryBrush");
        tab.Name.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void Select(Tab tab)
    {
        if (_active == tab) return;
        var previous = _active;
        _active = tab;
        if (previous is not null && _tabs.Contains(previous))
        {
            previous.Pane.OnHidden();
            previous.Pane.Visibility = Visibility.Collapsed;
        }
        tab.Pane.Visibility = Visibility.Visible;
        tab.Pane.OnShown();
        foreach (var each in _tabs) StyleHeader(each);
        UpdateHeader(tab);
        UpdateTabBar();
        tab.Header.BringIntoView();
        // 가려진 탭에 있던 키보드 포커스를 창으로 가져와야 단축키가 새 탭으로 간다.
        if (IsActive) Keyboard.Focus(this);
    }

    private void UpdateTabBar() => TabBar.Visibility = _fullscreen ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>
    /// 메뉴가 열린 채 메뉴 단추를 누르면, 단추를 누르는 순간 메뉴가 먼저 닫히고 이어서 단추가 눌린다.
    /// 그때 다시 열지 않아야 한 번 더 누르면 닫히는 것처럼 보이므로, 방금 닫힌 메뉴는 다시 열지 않는다.
    /// </summary>
    private void OnMenuClick(object sender, RoutedEventArgs e)
    {
        if (Environment.TickCount64 - _menuClosedAt < MenuReopenGuardMs) return;
        ShowMenu();
    }

    /// <summary>
    /// 메뉴 단추 아래에 메뉴를 띄운다. items가 없으면 창 메뉴(새 탭, 열기, 지금 탭의 파일 항목, 설정, 버전)를,
    /// 있으면 그 항목들(다른 형식으로 저장 목록 등)을 띄운다.
    /// </summary>
    public void ShowMenu(IReadOnlyList<Control>? items = null)
    {
        // 전체 화면에서는 메뉴 단추가 가려져 있으므로 마우스 자리에 띄운다.
        var menu = _fullscreen
            ? new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint }
            : new ContextMenu { PlacementTarget = MenuButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var item in items ?? BuildMenuItems()) menu.Items.Add(item);
        if (menu.Items.Count == 0) return;
        menu.Closed += (_, _) => _menuClosedAt = Environment.TickCount64;
        menu.IsOpen = true;
    }

    /// <summary>창 메뉴의 항목들(새 탭, 열기, 지금 탭의 파일 항목, 설정, 버전). AI 연동도 화면에 띄우지 않고 이 목록으로 메뉴를 고른다.</summary>
    internal List<Control> BuildMenuItems()
    {
        var pane = ActivePane;
        var items = new List<Control>
        {
            MenuEntry("새 탭", NewTab, "Ctrl+T"),
            MenuEntry("열기", pane.ShowOpenDialog, "Ctrl+O"),
        };
        items.AddRange(pane.FileMenuItems());
        items.Add(MenuEntry("인쇄 현황", () => PrintStatusWindow.Open(this), ""));
        items.Add(MenuEntry("AI 채팅", ToggleChat, "Ctrl+Shift+A"));
        // 설정은 하위 메뉴로 한 번 더 들어가지 않게 그대로 펼친다. 테마만 고를 것이 많아 하위 메뉴로 둔다.
        items.Add(new Separator());
        items.AddRange(pane.SettingsMenuItems());
        items.Add(new Separator());
        items.Add(new MenuItem { Header = WindowTitle, IsEnabled = false });
        // 설정 항목은 앞에 체크 표시 자리가 있으므로, 나머지 항목도 같은 자리를 비워 글자 줄을 맞춘다.
        foreach (var item in items.OfType<MenuItem>().Where(i => i.Header is string))
            item.Header = ViewerPane.MenuHeader((string)item.Header, false);
        return items;
    }

    /// <summary>탭 순서대로의 탭과, 그 가운데 보이는 탭의 번호. AI 연동이 상태를 알릴 때 쓴다.</summary>
    internal (IReadOnlyList<ViewerPane> Panes, int Active) TabsForAutomation() =>
        (_tabs.Select(t => t.Pane).ToList(), _active is null ? -1 : _tabs.IndexOf(_active));

    /// <summary>번호(0부터)의 탭을 보여 준다. 없는 번호면 false.</summary>
    internal bool SelectTabAt(int index)
    {
        if (index < 0 || index >= _tabs.Count) return false;
        Select(_tabs[index]);
        return true;
    }

    /// <summary>번호의 탭을 닫는다. 저장하지 않은 내용이 있으면 사람이 닫을 때처럼 저장할지 묻는 창이 뜬다.</summary>
    internal bool CloseTabAt(int index)
    {
        if (index < 0 || index >= _tabs.Count) return false;
        CloseTab(_tabs[index]);
        return true;
    }

    private static MenuItem MenuEntry(string text, Action action, string gesture)
    {
        var item = new MenuItem { Header = text, InputGestureText = gesture };
        item.Click += (_, _) => action();
        return item;
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    /// <summary>
    /// 앱이 그린 제목 줄은 최대화하면 창 테두리만큼 화면 밖으로 밀려나므로 그만큼 안으로 들인다.
    /// 전체 화면은 Windows 기본 테두리로 돌아가 있으므로 들이지 않는다.
    /// </summary>
    private void OnStateChanged(object? sender, EventArgs e)
    {
        var maximized = WindowState == WindowState.Maximized;
        Root.Margin = maximized && !_fullscreen ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
        MaxButton.Content = maximized ? RestoreGlyph : MaximizeGlyph;
        MaxButton.ToolTip = maximized ? "이전 크기로" : "최대화";
    }

    /// <summary>빈 탭을 새로 만들어 보여 준다.</summary>
    public void NewTab() => AddTab((string?)null);

    private void OnNewTabClick(object sender, RoutedEventArgs e) => NewTab();

    // 탭이 넘칠 때도 새 탭 단추와 창을 끌 빈 곳이 밀려나지 않게 탭들이 차지할 너비를 막아 둔다.
    private void OnTabBarSizeChanged(object sender, SizeChangedEventArgs e) =>
        TabScroll.MaxWidth = Math.Max(0, TabBar.ActualWidth - MenuButton.ActualWidth - MenuButton.Margin.Left - MenuButton.Margin.Right
                                         - NewTabButton.Width - NewTabButton.Margin.Left - CaptionButtons.ActualWidth - DragSpace);

    /// <summary>탭을 닫는다. 저장하지 않은 내용이 있으면 먼저 묻고, 닫지 않기로 했으면 false. 마지막 탭을 닫으면 창도 닫힌다.</summary>
    private bool CloseTab(Tab tab)
    {
        if (!_tabs.Contains(tab)) return true;
        // 무엇을 저장할지 묻는 동안 그 탭이 보이게 한다.
        if (tab.Pane.HasUnsavedChanges) Select(tab);
        if (!tab.Pane.ConfirmClose(() => CloseTab(tab))) return false;
        Detach(tab);
        tab.Pane.Release();
        return true;
    }

    /// <summary>탭을 이 창에서 떼어 낸다. 남은 탭이 없으면 창을 닫는다.</summary>
    private void Detach(Tab tab)
    {
        var index = _tabs.IndexOf(tab);
        tab.Pane.HeaderChanged -= OnPaneHeaderChanged;
        _tabs.RemoveAt(index);
        TabStrip.Children.Remove(tab.Header);
        Panes.Children.Remove(tab.Pane);
        if (_tabs.Count == 0)
        {
            _closeConfirmed = true;
            Close();
            return;
        }
        if (_active == tab) Select(_tabs[Math.Min(index, _tabs.Count - 1)]);
        UpdateTabBar();
    }

    private void MoveToNewWindow(Tab tab)
    {
        if (_tabs.Count < 2) return;
        Detach(tab);
        new MainWindow(_plugins, tab.Pane)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = Left + 32,
            Top = Top + 32,
            Width = ActualWidth,
            Height = ActualHeight,
        }.Show();
    }

    /// <summary>
    /// 파일들을 연다. 이미 열려 있는 파일은 그 탭을 보여 주기만 해서, 같은 파일을 여러 번 열어도 하나만 뜬다.
    /// 처음 여는 파일은 from(없으면 지금 탭)이 비어 있으면 거기에, 아니면 새 탭에 연다. 설정에서 새 창으로 열기를 켰으면 새 창에 연다.
    /// 마지막 파일이 보이는 창을 돌려준다.
    /// </summary>
    public MainWindow OpenFiles(IReadOnlyList<string> paths, ViewerPane? from = null)
    {
        var shown = this;
        foreach (var path in paths.Select(FullPath))
        {
            if (Find(path) is { } found)
            {
                found.Window.Select(found.Tab);
                shown = found.Window;
                continue;
            }
            var empty = from is { IsEmpty: true } ? from : _active is { Pane.IsEmpty: true } ? _active.Pane : null;
            if (empty is not null && _tabs.FirstOrDefault(t => t.Pane == empty) is { } tab)
            {
                Select(tab);
                empty.OpenFile(path);
                shown = this;
            }
            else if (Settings.Current.OpenInNewWindow)
            {
                shown = new MainWindow(_plugins, [path]);
                shown.Show();
            }
            else
            {
                AddTab(path);
                shown = this;
            }
        }
        if (shown != this) shown.BringToFront();
        return shown;
    }

    /// <summary>이 파일을 열어 둔 탭을 모든 창에서 찾는다. path는 FullPath로 맞춘 경로여야 한다.</summary>
    private static (MainWindow Window, Tab Tab)? Find(string path)
    {
        foreach (var window in All)
            foreach (var tab in window._tabs)
                if (tab.Pane.FilePath is { } open && string.Equals(FullPath(open), path, StringComparison.OrdinalIgnoreCase))
                    return (window, tab);
        return null;
    }

    private static string FullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    /// <summary>
    /// 다른 프로세스가 넘긴 열기 요청을 받는다(탐색기에서 파일을 더블클릭했을 때). 가장 최근에 쓴 창에 열고, 파일이 보이는 창을 앞으로 올린다.
    /// 파일 없이 앱만 또 켰으면 켤 때마다 빈 탭을 하나 새로 만든다. 떠 있는 창이 없으면 false.
    /// </summary>
    public static bool OpenExternal(IReadOnlyList<string> paths)
    {
        var window = _lastActive is not null && All.Contains(_lastActive) ? _lastActive : All.FirstOrDefault();
        if (window is null) return false;
        if (paths.Count == 0) window.NewTab();
        window.OpenFiles(paths).BringToFront();
        return true;
    }

    private void BringToFront()
    {
        if (Automation.AutomationTools.SuppressFocus) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (NativeMethods.IsIconic(hwnd)) NativeMethods.ShowWindow(hwnd, NativeMethods.ShowRestore);
        Activate();
        NativeMethods.SetForegroundWindow(hwnd);
    }

    public void ToggleFullscreen()
    {
        // 앱이 그린 제목 줄은 전체 화면에서 쓰지 않으므로, 그동안은 Windows 기본 테두리로 돌려서 화면을 빈틈없이 덮게 한다.
        if (!_fullscreen)
        {
            _restoreState = WindowState;
            _fullscreen = true;
            _chrome = WindowChrome.GetWindowChrome(this);
            WindowChrome.SetWindowChrome(this, null);
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Normal;
            WindowState = WindowState.Maximized;
        }
        else
        {
            _fullscreen = false;
            WindowStyle = WindowStyle.SingleBorderWindow;
            if (_chrome is not null) WindowChrome.SetWindowChrome(this, _chrome);
            WindowState = _restoreState;
        }
        OnStateChanged(this, EventArgs.Empty);
        foreach (var tab in _tabs) tab.Pane.ApplyFullscreen(_fullscreen);
        UpdateTabBar();
        TakeKeyboardFocus();
    }

    public void TakeKeyboardFocus()
    {
        // AI가 다루는 동안에는 창 안의 포커스만 옮기고, 창을 앞으로 올려 사람이 쓰던 창의 포커스를 뺏지 않는다.
        if (Automation.AutomationTools.SuppressFocus)
        {
            Keyboard.Focus(this);
            return;
        }
        Activate();
        NativeMethods.SetFocus(new WindowInteropHelper(this).Handle);
        Keyboard.Focus(this);
    }

    /// <summary>이 창의 모든 탭에 닫아도 되는지 묻는다. 도장을 저장하기로 한 탭이 있으면 false를 돌려주고 저장이 끝난 뒤 retry를 부른다.</summary>
    private bool ConfirmCloseTabs(Action retry)
    {
        foreach (var tab in _tabs.ToList())
        {
            if (!tab.Pane.HasUnsavedChanges) continue;
            Select(tab);
            if (!tab.Pane.ConfirmClose(retry)) return false;
        }
        return true;
    }

    /// <summary>앱을 끝내기 전에 모든 창의 모든 탭에 묻는다.</summary>
    public static bool ConfirmCloseAll(Action retry) => All.ToList().All(window => window.ConfirmCloseTabs(retry));

    /// <summary>어느 창의 어느 탭에든 저장하지 않은 내용이 있는지.</summary>
    public static bool HasUnsavedChanges => All.Any(window => window._tabs.Any(tab => tab.Pane.HasUnsavedChanges));

    /// <summary>어느 창의 어느 탭에서든 파일을 열거나 저장하는 등 하는 일이 있는지.</summary>
    public static bool IsAnyWorking => All.Any(window => window._tabs.Any(tab => tab.Pane.IsWorking));

    /// <summary>
    /// 앱을 껐다 켤 때(업데이트) 다시 열 파일들. 열어 둔 탭을 모두 담고, 다시 켰을 때 보일 탭이 되도록 last(없으면 지금 보는 탭)를 맨 뒤에 둔다.
    /// </summary>
    public static IReadOnlyList<string> FilesToReopen(string? last = null)
    {
        var files = All.SelectMany(window => window._tabs).Select(tab => tab.Pane.FilePath).OfType<string>().Select(FullPath).Where(File.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var window = _lastActive is not null && All.Contains(_lastActive) ? _lastActive : All.FirstOrDefault();
        last = last is not null ? FullPath(last) : window?._active?.Pane.FilePath is { } shown ? FullPath(shown) : null;
        if (last is null) return files;
        files.RemoveAll(file => string.Equals(file, last, StringComparison.OrdinalIgnoreCase));
        files.Add(last);
        return files;
    }

    public static void SetAllEnabled(bool enabled)
    {
        foreach (var window in All) window.IsEnabled = enabled;
    }

    // 제목 표시줄을 조작 막대와 같은 색으로 맞춘다(Windows 11 22000 이상, 그 아래에서는 무시된다).
    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        Themes.ApplyTitleBar(this);
        var hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(hwnd)?.AddHook(CaptionHook);
        CenterOnLauncherMonitor(hwnd);
        MouseMove += (_, _) => SetMaxHover(false);
        Motion.FadeIn((FrameworkElement)Content, rise: 0);
    }

    /// <summary>
    /// 최대화 단추 자리를 Windows에 최대화 단추(HTMAXBUTTON)라고 알려서, 마우스를 올렸을 때 창 배치 메뉴가 뜨게 한다.
    /// 그 대신 이 단추의 마우스 입력은 Windows가 받으므로 올린 모양과 누르기는 여기서 처리한다.
    /// </summary>
    private IntPtr CaptionHook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (message)
        {
            case NativeMethods.WmNcHitTest when OverMaxButton(lParam):
                handled = true;
                return NativeMethods.HtMaxButton;
            case NativeMethods.WmNcMouseMove:
                SetMaxHover(wParam == NativeMethods.HtMaxButton);
                if (_maxHover) NativeMethods.TrackNonClientLeave(hwnd);
                break;
            case NativeMethods.WmNcMouseLeave:
                SetMaxHover(false);
                _maxPressed = false;
                break;
            case NativeMethods.WmNcLButtonDown when wParam == NativeMethods.HtMaxButton:
                _maxPressed = true;
                handled = true;
                break;
            case NativeMethods.WmNcLButtonUp when wParam == NativeMethods.HtMaxButton:
                if (_maxPressed) ToggleMaximize();
                _maxPressed = false;
                handled = true;
                break;
        }
        return IntPtr.Zero;
    }

    private bool OverMaxButton(IntPtr lParam)
    {
        if (_fullscreen || !MaxButton.IsVisible) return false;
        var value = lParam.ToInt64();
        var point = MaxButton.PointFromScreen(new Point((short)(value & 0xFFFF), (short)((value >> 16) & 0xFFFF)));
        return point.X >= 0 && point.Y >= 0 && point.X < MaxButton.ActualWidth && point.Y < MaxButton.ActualHeight;
    }

    private void SetMaxHover(bool hover)
    {
        if (_maxHover == hover) return;
        _maxHover = hover;
        MaxButton.Tag = hover ? "hover" : null;
    }

    /// <summary>파일을 연 창이 있는 모니터의 작업 영역 가운데로 옮긴다. 창이 작업 영역보다 크면 왼쪽 위에 맞춘다.</summary>
    private void CenterOnLauncherMonitor(IntPtr hwnd)
    {
        if (OpenedFrom == IntPtr.Zero) return;
        NativeMethods.GetWindowThreadProcessId(OpenedFrom, out var owner);
        if (owner == Environment.ProcessId || NativeMethods.WorkAreaOf(OpenedFrom) is not { } work
            || !NativeMethods.GetWindowRect(hwnd, out var rect)) return;
        // 기억해 둔 크기가 이 모니터보다 크면(더 큰 모니터에서 쓰던 크기) 작업 영역에 맞게 줄인다.
        int width = Math.Min(rect.Right - rect.Left, work.Right - work.Left);
        int height = Math.Min(rect.Bottom - rect.Top, work.Bottom - work.Top);
        var x = work.Left + (work.Right - work.Left - width) / 2;
        var y = work.Top + (work.Bottom - work.Top - height) / 2;
        NativeMethods.PlaceWindow(hwnd, x, y, width, height);
    }

    /// <summary>
    /// 마지막으로 닫은 창의 크기와 최대화 여부로 연다. AI 연동으로 켠 앱은 사람이 쓰던 크기를 따르지 않고(최대화하면 화면 위로 올라온다)
    /// 기본 크기로 연다.
    /// </summary>
    private void RestoreSize()
    {
        var settings = Settings.Current;
        if (Automation.AutomationTools.LaunchedForAutomation) return;
        if (settings.WindowWidth >= MinWidth && settings.WindowHeight >= MinHeight)
        {
            Width = settings.WindowWidth;
            Height = settings.WindowHeight;
        }
        if (settings.WindowMaximized) WindowState = WindowState.Maximized;
    }

    /// <summary>닫는 창의 크기와 최대화 여부를 다음에 열 때 쓰도록 남긴다. 최대화나 전체 화면이면 그 전의 크기를 남긴다.</summary>
    private void RememberSize()
    {
        if (Automation.AutomationTools.LaunchedForAutomation) return;
        var settings = Settings.Current;
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (bounds.IsEmpty || bounds.Width < MinWidth || bounds.Height < MinHeight) return;
        settings.WindowWidth = Math.Round(bounds.Width);
        settings.WindowHeight = Math.Round(bounds.Height);
        settings.WindowMaximized = _fullscreen ? _restoreState == WindowState.Maximized : WindowState == WindowState.Maximized;
        settings.Save();
    }

    private void OnActivated(object? sender, EventArgs e) => _lastActive = this;

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (HandleShortcut(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers)) e.Handled = true;
        // 채팅 창에 치는 글자·방향키는 탭의 단축키(쪽 넘기기, F 전체 화면 등)로 쓰지 않는다.
        else if (_chat?.Contains(e.OriginalSource) != true) _active?.Pane.HandleKey(e);
    }

    private void OnChatClick(object sender, RoutedEventArgs e) => ToggleChat();

    /// <summary>오른쪽 AI 채팅을 열거나 닫는다. 대화는 닫아도 남아 있다가 다시 열면 이어진다.</summary>
    public void ToggleChat()
    {
        if (_chat is null)
        {
            _chat = new Agent.ChatPanel();
            _chat.CloseRequested += ToggleChat;
            ChatHost.Content = _chat;
        }
        var open = ChatHost.Visibility != Visibility.Visible;
        ChatHost.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (open) _chat.FocusInput();
        else TakeKeyboardFocus();
    }

    /// <summary>창이 맡는 단축키(탭 넘기기·새 탭·탭 닫기). 처리했으면 true. 웹 편집기 안에서 누른 키도 탭이 여기로 넘긴다.</summary>
    public bool HandleShortcut(Key key, ModifierKeys modifiers)
    {
        if (!modifiers.HasFlag(ModifierKeys.Control)) return false;
        if (key == Key.Tab && _tabs.Count > 1)
        {
            var step = modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1;
            Select(_tabs[(_tabs.IndexOf(_active!) + step + _tabs.Count) % _tabs.Count]);
            return true;
        }
        if (key == Key.A && modifiers.HasFlag(ModifierKeys.Shift))
        {
            ToggleChat();
            return true;
        }
        if (key == Key.T)
        {
            NewTab();
            return true;
        }
        if (key is Key.W or Key.F4 && _active is not null)
        {
            CloseTab(_active);
            return true;
        }
        return false;
    }

    private void OnTabWheel(object sender, MouseWheelEventArgs e)
    {
        TabScroll.ScrollToHorizontalOffset(TabScroll.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    // 탭 줄 위에 놓은 파일. 탭 안에 놓은 것은 그 탭이 먼저 받아 처리한다.
    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Handled || e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files) return;
        e.Handled = true;
        OpenFiles(files);
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!ClosingForUpdate && !_closeConfirmed && !ConfirmCloseTabs(Close))
        {
            e.Cancel = true;
            return;
        }
        _chat?.Stop();
        RememberSize();
        foreach (var tab in _tabs) tab.Pane.Release();
        if (_lastActive == this) _lastActive = null;
    }
}
