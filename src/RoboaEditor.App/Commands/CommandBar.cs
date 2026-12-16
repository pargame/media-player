using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace RoboaEditor.App;

/// <summary>
/// 명령 묶음들로 만드는 한 줄짜리 도구 막대. 창이 좁아 다 들어가지 않으면 뒤쪽 묶음부터 맨 끝의 더 보기 메뉴로 들어간다.
/// 명령의 상태(켜짐, 쓸 수 있는지, 글자)는 Refresh를 부를 때 다시 묻는다.
/// </summary>
internal sealed class CommandBar : Border
{
    private const string MoreGlyph = "\uE712", ChevronGlyph = "\uE70D";

    private readonly List<(CommandGroup Group, FrameworkElement View)> _groups = [];
    private readonly List<Action> _refresh = [];
    private readonly OverflowRow _row = new();
    private readonly Button _more;

    public CommandBar(IReadOnlyList<CommandGroup> groups)
    {
        Padding = new Thickness(8, 4, 8, 4);
        BorderThickness = new Thickness(0, 0, 0, 1);
        SetResourceReference(BackgroundProperty, "BarBrush");
        SetResourceReference(BorderBrushProperty, "DividerBrush");
        Focusable = false;
        foreach (var group in groups)
        {
            var view = new StackPanel { Orientation = Orientation.Horizontal };
            if (_groups.Count > 0)
            {
                var line = new Rectangle { Width = 1, Margin = new Thickness(4, 6, 4, 6) };
                line.SetResourceReference(Shape.FillProperty, "ChipBorderBrush");
                view.Children.Add(line);
            }
            foreach (var command in group.Commands) view.Children.Add(Build(command));
            _groups.Add((group, view));
            _row.Children.Add(view);
        }
        _more = new Button { Content = MoreGlyph, ToolTip = "더 보기", Style = (Style)FindResource("BarButton") };
        _more.Click += (_, _) => OpenMore();
        _row.Children.Add(_more);
        Child = _row;
        Refresh();
    }

    public void Refresh()
    {
        foreach (var refresh in _refresh) refresh();
    }

    private void OpenMore()
    {
        var menu = new ContextMenu { PlacementTarget = _more, Placement = PlacementMode.Bottom };
        menu.Fill(_groups.Where(g => g.View.Visibility == Visibility.Hidden).Select(g => g.Group));
        menu.IsOpen = true;
    }

    private FrameworkElement Build(Command command)
    {
        ButtonBase button = command.IsOn is null ? new Button() : new ToggleButton();
        button.SetResourceReference(StyleProperty, command.IsOn is null ? "BarButton" : "BarToggle");
        button.ToolTip = command.Tip;
        var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        if (command.Glyph is null)
        {
            text.SetResourceReference(TextBlock.FontFamilyProperty, "TextFont");
            text.FontSize = 12;
        }
        else text.Text = command.Glyph;
        var content = new DockPanel();
        if (command.Items is not null || command.Panel is not null)
        {
            var chevron = new TextBlock { Text = ChevronGlyph, FontSize = 7, Margin = new Thickness(4, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 };
            DockPanel.SetDock(chevron, Dock.Right);
            content.Children.Add(chevron);
        }
        if (command.Underline is { } underline)
        {
            var mark = new Rectangle { Height = 3, RadiusX = 1.5, RadiusY = 1.5, Margin = new Thickness(0, 1, 0, 0) };
            content.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { text, mark } });
            _refresh.Add(() => mark.Fill = underline() ?? Brushes.Transparent);
        }
        else content.Children.Add(text);
        button.Content = content;
        if (!double.IsNaN(command.Width))
        {
            // 너비를 정한 단추는 글자가 바뀌어도 자리가 흔들리지 않게 왼쪽에 맞춘다.
            button.Width = content.Width = command.Width;
            content.Width -= 12;
        }

        button.Click += (_, _) =>
        {
            if (command.Panel is { } panel) OpenPanel(button, panel);
            else if (command.Items is { } items) OpenItems(button, items);
            else command.Run();
            Refresh();
        };
        _refresh.Add(() =>
        {
            button.IsEnabled = command.Enabled;
            if (command.Glyph is null) text.Text = command.Label?.Invoke() ?? command.Name;
            if (button is ToggleButton toggle) toggle.IsChecked = command.IsOn!();
        });
        return button;
    }

    private static void OpenItems(UIElement target, IReadOnlyList<Command> items)
    {
        var menu = new ContextMenu { PlacementTarget = target, Placement = PlacementMode.Bottom };
        foreach (var item in items) menu.Items.Add(item.ToMenuItem());
        menu.IsOpen = true;
    }

    private static void OpenPanel(UIElement target, Func<Action, UIElement> build)
    {
        var popup = new Popup { PlacementTarget = target, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, VerticalOffset = 4 };
        var frame = new Border { Padding = new Thickness(10), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Child = build(() => popup.IsOpen = false) };
        frame.SetResourceReference(BackgroundProperty, "MenuBrush");
        frame.SetResourceReference(BorderBrushProperty, "MenuBorderBrush");
        popup.Child = frame;
        popup.IsOpen = true;
    }

    /// <summary>한 줄로 놓다가 넘치는 것부터 숨기는 판. 마지막 자식은 숨긴 것이 있을 때만 보이는 더 보기 단추다.</summary>
    private sealed class OverflowRow : Panel
    {
        protected override Size MeasureOverride(Size available)
        {
            var endless = new Size(double.PositiveInfinity, double.PositiveInfinity);
            foreach (UIElement child in InternalChildren) child.Measure(endless);
            var items = InternalChildren.Cast<UIElement>().ToList();
            var (more, groups) = (items[^1], items[..^1]);
            var total = groups.Sum(g => g.DesiredSize.Width);
            var fits = total <= available.Width;
            var room = fits ? double.PositiveInfinity : available.Width - more.DesiredSize.Width;
            double used = 0;
            var hiding = false;
            foreach (var group in groups)
            {
                used += group.DesiredSize.Width;
                hiding |= used > room;
                group.Visibility = hiding ? Visibility.Hidden : Visibility.Visible;
            }
            more.Visibility = fits ? Visibility.Hidden : Visibility.Visible;
            return new Size(Math.Min(total, available.Width), items.Max(i => i.DesiredSize.Height));
        }

        protected override Size ArrangeOverride(Size final)
        {
            double x = 0;
            foreach (UIElement child in InternalChildren)
            {
                if (child.Visibility == Visibility.Hidden)
                {
                    child.Arrange(new Rect(0, 0, 0, 0));
                    continue;
                }
                child.Arrange(new Rect(x, 0, child.DesiredSize.Width, final.Height));
                x += child.DesiredSize.Width;
            }
            return final;
        }
    }
}
