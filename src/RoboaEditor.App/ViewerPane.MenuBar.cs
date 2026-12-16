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
    /// <summary>꺼내 둔 항목이 바뀌면 모든 탭이 단추를 다시 그린다.</summary>
    private static event Action? PinsChanged;

    private Point? _pinDragStart;
    // 끌고 있는 항목이 들어갈 자리에 비워 두는 점선 상자.
    private Grid? _pinSlot;

    /// <summary>창 메뉴를 띄울 자리(이 탭의 메뉴 단추).</summary>
    internal FrameworkElement MenuAnchor => MenuButton;

    /// <summary>창 메뉴의 도구 항목: 글 고치기, 사진 고치기, 도장·서명·로고 넣기, 구간 잘라 저장. 지금 탭에서 할 수 있는 것만 담는다.</summary>
    public IEnumerable<Control> ToolMenuItems()
    {
        if (_kind == MediaKind.Document && CanEditText)
            yield return Item(MenuHeader("글 고치기", TextSourceShown), () =>
            {
                if (_draft) ShowDraftSource(!_draftSource);
                else _ = SetTextEditingAsync(!TextEditing);
            });
        if (CanEditPhoto)
            yield return Item(MenuHeader("사진 고치기", PhotoMode), () => ShowPhotoPanel(!PhotoMode));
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
    }

    private void OnMenuButtonClick(object sender, RoutedEventArgs e) => Shell?.OnMenuButton();

    private void OnChatButtonClick(object sender, RoutedEventArgs e) => Shell?.ToggleChat();

    /// <summary>꺼내 둔 단추를 지금 탭의 메뉴에 맞게 다시 그린다. 탭 상태가 바뀌거나 메뉴를 고른 뒤에 부른다.</summary>
    internal void RefreshPins()
    {
        if (Shell is not { } shell || !IsVisible || MenuPinDrag.Active) return;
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
        MenuPinDrag.Start(this, button, name, pinned: true);
    }

    /// <summary>
    /// 끌고 있는 항목이 들어갈 자리를 점선 상자로 비워 보인다. cursor가 조작 막대 위(바로 위 조금까지)면 놓을 수 있는 자리를 돌려주고,
    /// 아니면 null을 돌려주면서 메뉴에서 꺼내는 중일 때만 맨 뒤 자리를 옅게 보여 어디에 놓는지 알린다.
    /// </summary>
    internal (string? After, NativeMethods.ScreenPoint Place)? ShowPinSlot(string name, double width, NativeMethods.ScreenPoint? cursor)
    {
        const double reach = 24;
        var at = cursor is { } c ? ControlBar.PointFromScreen(new Point(c.X, c.Y)) : new Point(-1, -1);
        var over = at.X >= 0 && at.X <= ControlBar.ActualWidth && at.Y >= -reach && at.Y <= ControlBar.ActualHeight;
        var all = PinnedBar.Children.OfType<ToggleButton>().ToList();
        var others = all.Where(b => (string)b.Tag != name).ToList();
        var pinned = others.Count < all.Count;
        if (!over && pinned)
        {
            HidePinSlot();
            return null;
        }
        var x = over ? ControlBar.TranslatePoint(at, PinnedBar).X : double.PositiveInfinity;
        // 가운데가 커서보다 왼쪽에 있는 단추들 뒤에 넣는다. 끌고 있는 단추 자신은 세지 않는다.
        var after = others.TakeWhile(b => b.TranslatePoint(new Point(b.ActualWidth / 2, 0), PinnedBar).X < x).LastOrDefault();
        var own = all.FindIndex(b => (string)b.Tag == name);
        FrameworkElement place;
        if (own >= 0 && (own == 0 ? null : all[own - 1]) == after)
        {
            // 제자리면 비워 둘 것 없이 흐려진 단추 자리로 돌아간다.
            HidePinSlot();
            place = all[own];
        }
        else
        {
            _pinSlot ??= PinSlot();
            _pinSlot.Width = width;
            _pinSlot.Opacity = over ? 1 : 0.5;
            var index = after is null ? 0 : PinnedBar.Children.IndexOf(after) + 1;
            var now = PinnedBar.Children.IndexOf(_pinSlot);
            if (now >= 0 && now < index) index--;
            if (now != index)
            {
                PinnedBar.Children.Remove(_pinSlot);
                PinnedBar.Children.Insert(index, _pinSlot);
            }
            place = _pinSlot;
        }
        if (!over) return null;
        PinnedBar.UpdateLayout();
        MenuArea.UpdateLayout();
        UpdateLayout();
        return ((string?)after?.Tag, MenuPinDrag.GhostCorner(place.PointToScreen(new Point(0, 0)), VisualTreeHelper.GetDpi(this).DpiScaleX));
    }

    internal void HidePinSlot()
    {
        if (_pinSlot is not null) PinnedBar.Children.Remove(_pinSlot);
    }

    private static Grid PinSlot()
    {
        var outline = new System.Windows.Shapes.Rectangle { RadiusX = 17, RadiusY = 17, StrokeThickness = 1.5, StrokeDashArray = [3, 3] };
        outline.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "AccentBrush");
        outline.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "SelectionBrush");
        return new Grid { Height = 34, Margin = new Thickness(0, 0, 6, 0), Children = { outline } };
    }

    /// <summary>꺼내 둔 메뉴 항목의 목록(설정에 남김)과, 메뉴 항목을 끌어 꺼내는 일.</summary>
    internal static class MenuPins
    {
        /// <summary>메뉴를 띄울 때 부른다. 항목을 잡아 pane의 조작 막대로 끌 수 있게 하고, 그럴 수 있다는 안내를 맨 아래에 적는다.</summary>
        public static void EnableDrag(ContextMenu menu, ViewerPane pane)
        {
            Point? start = null;
            foreach (var (name, item) in Pinnable(menu.Items.OfType<Control>()))
            {
                item.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(menu);
                item.PreviewMouseMove += (_, e) =>
                {
                    if (e.LeftButton != MouseButtonState.Pressed || start is not { } from || !Moved(from, e.GetPosition(menu))) return;
                    start = null;
                    MenuPinDrag.Start(pane, item, name, pinned: false, () => menu.IsOpen = false);
                };
            }
            menu.Items.Add(Hint());
        }

        // 눌리지 않는 글. 메뉴 항목의 글자 줄에 맞추고 손잡이 그림을 앞에 둔다.
        private static MenuItem Hint()
        {
            var grip = new TextBlock { Text = GripGlyph, Width = 24, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            grip.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
            var text = new TextBlock { Text = "자주 쓰는 항목은 잡아서 아래 막대로\n끌어 놓으면 단추로 꺼내져요", FontSize = 12, LineHeight = 17 };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { grip, text } };
            row.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            return new MenuItem { Header = row, Tag = Fixed, IsHitTestVisible = false, Focusable = false };
        }

        /// <summary>꺼낼 수 있는 항목(하위 메뉴가 없고 글자가 있는 항목)을 이름으로 찾을 수 있게 모은다.</summary>
        public static Dictionary<string, MenuItem> Pinnable(IEnumerable<Control> items)
        {
            var found = new Dictionary<string, MenuItem>();
            foreach (var item in items.OfType<MenuItem>())
                if (item.Items.Count == 0 && !Equals(item.Tag, Fixed) && Name(item) is { } name) found.TryAdd(name, item);
            return found;
        }

        private const string GripGlyph = "\uE76F";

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
