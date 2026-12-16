using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace RoboaEditor.App;

/// <summary>명령의 단축키. 글자를 치는 중(Typing)에도 들을지는 명령마다 다르다.</summary>
internal sealed record Shortcut(Key Key, ModifierKeys Modifiers = ModifierKeys.None, bool Typing = false)
{
    public bool Matches(Key key, ModifierKeys modifiers, bool typing) => key == Key && modifiers == Modifiers && (Typing || !typing);

    public override string ToString()
    {
        var name = Key switch { Key.OemPlus or Key.Add => "+", Key.OemMinus or Key.Subtract => "-", Key.Delete => "Delete", >= Key.D0 and <= Key.D9 => $"{Key - Key.D0}", _ => Key.ToString() };
        return string.Concat(Modifiers.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "", Modifiers.HasFlag(ModifierKeys.Shift) ? "Shift+" : "",
            Modifiers.HasFlag(ModifierKeys.Alt) ? "Alt+" : "", name);
    }
}

/// <summary>
/// 사용자가 시킬 수 있는 일 하나. 도구 막대의 단추, 오른쪽 클릭 메뉴, 단축키가 모두 같은 명령에서 나온다.
/// Items가 있으면 누를 때 하위 메뉴를, Panel이 있으면 펼침 판(색 고르기 등)을 연다.
/// </summary>
internal sealed class Command(string name, Action? run = null)
{
    public string Name { get; } = name;

    /// <summary>단추에 그릴 아이콘(아이콘 글꼴의 글자). 없으면 Label을, 그것도 없으면 Name을 글자로 쓴다.</summary>
    public string? Glyph { get; init; }

    /// <summary>단추에 보일 글자. 글꼴 이름처럼 그때그때 달라지는 것은 함수로 준다.</summary>
    public Func<string>? Label { get; init; }

    /// <summary>글자 단추의 너비를 고정할 때.</summary>
    public double Width { get; init; } = double.NaN;

    public IReadOnlyList<Shortcut> Shortcuts { get; init; } = [];

    /// <summary>켜고 끄는 명령이면 지금 켜져 있는지.</summary>
    public Func<bool>? IsOn { get; init; }

    public Func<bool>? CanRun { get; init; }

    public IReadOnlyList<Command>? Items { get; init; }

    /// <summary>펼침 판의 내용을 만든다. 받은 함수를 부르면 닫힌다.</summary>
    public Func<Action, UIElement>? Panel { get; init; }

    /// <summary>아이콘 아래에 긋는 색 줄(마지막에 고른 색).</summary>
    public Func<System.Windows.Media.Brush?>? Underline { get; init; }

    public bool Enabled => CanRun?.Invoke() ?? true;

    public void Run() => run?.Invoke();

    public string Tip => Shortcuts.Count > 0 ? $"{Name} ({Shortcuts[0]})" : Name;

    public Control ToMenuItem()
    {
        var item = new MenuItem { Header = Name, InputGestureText = Shortcuts.Count > 0 ? Shortcuts[0].ToString() : "", IsEnabled = Enabled };
        if (IsOn?.Invoke() == true) item.Header = ViewerPane.MenuHeader(Name, true);
        if (Items is { } items)
            foreach (var child in items) item.Items.Add(child.ToMenuItem());
        else item.Click += (_, _) => Run();
        return item;
    }
}

/// <summary>함께 놓이는 명령들. 도구 막대에서는 금으로, 메뉴에서는 구분선으로 나뉜다.</summary>
internal sealed record CommandGroup(string Name, IReadOnlyList<Command> Commands);

internal static class CommandGroups
{
    /// <summary>하위 항목까지 모든 명령.</summary>
    public static IEnumerable<Command> All(this IEnumerable<CommandGroup> groups)
    {
        static IEnumerable<Command> Walk(Command command) => (command.Items ?? []).SelectMany(Walk).Prepend(command);
        return groups.SelectMany(g => g.Commands).SelectMany(Walk);
    }

    /// <summary>누른 키를 단축키로 쓰는 명령을 한다. 했으면 true.</summary>
    public static bool RunShortcut(this IEnumerable<CommandGroup> groups, Key key, ModifierKeys modifiers, bool typing)
    {
        if (groups.All().FirstOrDefault(c => c.Shortcuts.Any(s => s.Matches(key, modifiers, typing))) is not { } command) return false;
        if (command.Enabled) command.Run();
        return true;
    }

    public static void Fill(this ItemsControl menu, IEnumerable<CommandGroup> groups)
    {
        foreach (var group in groups)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            foreach (var command in group.Commands.Where(c => c.Panel is null)) menu.Items.Add(command.ToMenuItem());
        }
    }
}
