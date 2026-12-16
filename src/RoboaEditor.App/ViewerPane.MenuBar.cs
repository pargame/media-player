using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace RoboaEditor.App;

/// <summary>
/// 조작 막대 오른쪽 끝의 메뉴 단추·AI 채팅 단추와, 그 왼쪽에 꺼내 둔 메뉴 항목들.
/// 메뉴에서 항목을 끌어 조작 막대에 놓으면 메뉴 단추 왼쪽에 단추로 꺼내 두고(설정에 남음), 꺼낸 단추를 끌어 밖에 놓거나 오른쪽 클릭으로 메뉴에 돌려놓는다.
/// 꺼낸 단추는 누를 때마다 지금 탭의 메뉴에서 같은 이름의 항목을 찾아 그대로 고르므로, 지금 탭에 그 항목이 없으면 단추도 숨긴다.
/// </summary>
public partial class ViewerPane
{
    private const string PinFormat = "RoboaEditor.MenuPin";

    /// <summary>꺼내 둔 항목이 바뀌면 모든 탭이 단추를 다시 그린다.</summary>
    private static event Action? PinsChanged;

    private Point? _pinDragStart;

    /// <summary>창 메뉴를 띄울 자리(이 탭의 메뉴 단추).</summary>
    internal FrameworkElement MenuAnchor => MenuButton;

    /// <summary>창 메뉴의 도구 항목: 글 고치기, 도장·서명·로고 넣기, 구간 잘라 저장. 지금 탭에서 할 수 있는 것만 담는다.</summary>
    public IEnumerable<Control> ToolMenuItems()
    {
        if (_kind == MediaKind.Document && CanEditText)
            yield return Item(MenuHeader("글 고치기", TextEditing), () => _ = SetTextEditingAsync(!TextEditing));
        if (CanStamp && !TextEditing)
            yield return Item(MenuHeader("도장·서명·로고 넣기", StampMode), () => ShowStampPanel(!StampMode));
        if (CanClip)
            yield return Item(MenuHeader("구간 잘라 GIF·MP4로 저장", ClipMode), () => ShowClipPanel(!ClipMode));
    }

    private void SetUpMenuBar()
    {
        // 닫은 탭이 남지 않게 화면에 붙어 있는 동안만 듣는다.
        Action changed = () => Dispatcher.BeginInvoke(RefreshPins);
        Loaded += (_, _) =>
        {
            PinsChanged += changed;
            RefreshPins();
        };
        Unloaded += (_, _) => PinsChanged -= changed;
        IsVisibleChanged += (_, _) => RefreshPins();
        // 꺼낸 단추가 없으면 놓을 자리의 너비가 0이므로, 조작 막대 어디에 놓아도 받는다.
        ControlBar.AllowDrop = true;
        ControlBar.DragOver += OnPinDragOver;
        ControlBar.DragLeave += (_, _) => PinDropHint(false);
        ControlBar.Drop += OnPinDrop;
    }

    private void OnMenuButtonClick(object sender, RoutedEventArgs e) => Shell?.OnMenuButton();

    private void OnChatButtonClick(object sender, RoutedEventArgs e) => Shell?.ToggleChat();

    /// <summary>꺼내 둔 단추를 지금 탭의 메뉴에 맞게 다시 그린다. 탭 상태가 바뀌거나 메뉴를 고른 뒤에 부른다.</summary>
    internal void RefreshPins()
    {
        if (Shell is not { } shell || !IsVisible) return;
        var items = MenuPins.Pinnable(shell.BuildMenuItems());
        PinnedBar.Children.Clear();
        foreach (var name in Settings.Current.PinnedMenu)
        {
            if (!items.TryGetValue(name, out var item)) continue;
            // 켜고 끄는 항목은 켜져 있을 때 눌린 모양으로 보인다. 누른 뒤에는 메뉴 상태로 다시 그린다.
            var button = new ToggleButton { Style = (Style)FindResource("ChipToggle"), IsChecked = MenuPins.IsChecked(item) };
            button.Content = name;
            button.Tag = name;
            button.IsEnabled = item.IsEnabled;
            button.Margin = new Thickness(0, 0, 6, 0);
            button.ToolTip = string.IsNullOrEmpty(item.InputGestureText) ? $"{name} · 끌어서 밖에 놓으면 메뉴로 돌아가요" : $"{name} ({item.InputGestureText})";
            button.Click += (_, _) => RunPin(name);
            button.PreviewMouseLeftButtonDown += (_, e) => _pinDragStart = e.GetPosition(this);
            button.PreviewMouseMove += (_, e) => DragPin(button, name, e);
            var unpin = new MenuItem { Header = "메뉴로 돌려놓기" };
            unpin.Click += (_, _) => MenuPins.Unpin(name);
            button.ContextMenu = new ContextMenu { Items = { unpin } };
            PinnedBar.Children.Add(button);
        }
    }

    /// <summary>꺼내 둔 단추를 누르면 지금 탭의 메뉴에서 같은 항목을 찾아 고른다.</summary>
    private void RunPin(string name)
    {
        if (Shell is not { } shell) return;
        if (MenuPins.Pinnable(shell.BuildMenuItems()).TryGetValue(name, out var item) && item.IsEnabled)
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
        else ShowStatus($"지금은 \"{name}\"을 할 수 없어요");
        Dispatcher.BeginInvoke(RefreshPins, System.Windows.Threading.DispatcherPriority.Background);
    }

    // 꺼낸 단추를 끌면 자리를 옮기고, 막대 밖에 놓으면 메뉴로 돌려놓는다.
    private void DragPin(ToggleButton button, string name, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _pinDragStart is not { } start || !MenuPins.Moved(start, e.GetPosition(this))) return;
        _pinDragStart = null;
        var result = DragDrop.DoDragDrop(button, new DataObject(PinFormat, name), DragDropEffects.Move);
        if (result == DragDropEffects.None) MenuPins.Unpin(name);
    }

    private void OnPinDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(PinFormat)) return;
        e.Effects = e.AllowedEffects.HasFlag(DragDropEffects.Move) ? DragDropEffects.Move : DragDropEffects.Copy;
        PinDropHint(true);
        e.Handled = true;
    }

    private void OnPinDrop(object sender, DragEventArgs e)
    {
        PinDropHint(false);
        if (e.Data.GetData(PinFormat) is not string name) return;
        e.Effects = e.AllowedEffects.HasFlag(DragDropEffects.Move) ? DragDropEffects.Move : DragDropEffects.Copy;
        e.Handled = true;
        // 놓은 자리보다 가운데가 왼쪽에 있는 단추들 뒤에 넣는다. 자기 자신은 세지 않는다.
        var x = e.GetPosition(PinnedBar).X;
        var before = PinnedBar.Children.OfType<FrameworkElement>()
            .Where(b => (string)b.Tag != name)
            .TakeWhile(b => b.TranslatePoint(new Point(b.ActualWidth / 2, 0), PinnedBar).X < x)
            .Select(b => (string)b.Tag)
            .LastOrDefault();
        MenuPins.Pin(name, before);
    }

    private void PinDropHint(bool show)
    {
        if (show) PinnedBar.SetResourceReference(Panel.BackgroundProperty, "HoverBrush");
        else PinnedBar.Background = Brushes.Transparent;
        PinnedBar.MinWidth = show ? 56 : 0;
    }

    /// <summary>꺼내 둔 메뉴 항목의 목록(설정에 남김)과, 메뉴 항목을 끌어 꺼내는 일.</summary>
    internal static class MenuPins
    {
        /// <summary>메뉴를 띄울 때 부른다. 꺼낼 수 있는 항목을 끌면 메뉴를 닫고 끌어 놓기를 시작한다.</summary>
        public static void EnableDrag(ContextMenu menu)
        {
            Point? start = null;
            foreach (var (name, item) in Pinnable(menu.Items.OfType<Control>()))
            {
                item.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(menu);
                item.PreviewMouseMove += (_, e) =>
                {
                    if (e.LeftButton != MouseButtonState.Pressed || start is not { } from || !Moved(from, e.GetPosition(menu))) return;
                    start = null;
                    DragDrop.DoDragDrop(item, new DataObject(PinFormat, name), DragDropEffects.Copy);
                    menu.IsOpen = false;
                };
            }
        }

        /// <summary>꺼낼 수 있는 항목(하위 메뉴가 없고 글자가 있는 항목)을 이름으로 찾을 수 있게 모은다.</summary>
        public static Dictionary<string, MenuItem> Pinnable(IEnumerable<Control> items)
        {
            var found = new Dictionary<string, MenuItem>();
            foreach (var item in items.OfType<MenuItem>())
                if (item.Items.Count == 0 && !Equals(item.Tag, Fixed) && Name(item) is { } name) found.TryAdd(name, item);
            return found;
        }

        /// <summary>메뉴에 있지만 꺼낼 수 없는 항목(버전 표시 등)의 Tag.</summary>
        public const string Fixed = "fixed";

        /// <summary>켜고 끄는 항목이 지금 켜져 있는지(앞에 체크 표시가 있는지).</summary>
        public static bool IsChecked(MenuItem item) =>
            item.Header is StackPanel { Children: [TextBlock mark, TextBlock] } && mark.Text.Length > 0;

        public static void Pin(string name, string? after)
        {
            var list = Settings.Current.PinnedMenu;
            list.Remove(name);
            list.Insert(after is null ? 0 : list.IndexOf(after) + 1, name);
            Settings.Current.Save();
            PinsChanged?.Invoke();
        }

        public static void Unpin(string name)
        {
            if (!Settings.Current.PinnedMenu.Remove(name)) return;
            Settings.Current.Save();
            PinsChanged?.Invoke();
        }

        public static bool Moved(Point from, Point to) =>
            Math.Abs(to.X - from.X) >= SystemParameters.MinimumHorizontalDragDistance
            || Math.Abs(to.Y - from.Y) >= SystemParameters.MinimumVerticalDragDistance;

        private static string? Name(MenuItem item) => item.Header switch
        {
            string text => text,
            StackPanel { Children: [TextBlock, TextBlock text] } => text.Text,
            _ => null,
        };
    }
}
