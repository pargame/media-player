using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace RoboaEditor.App;

/// <summary>
/// 저장할지 묻거나 실패를 알리는 창. 앱이 사용자에게 묻고 알리는 것은 모두 여기로 한다. 단추에는 누르면 할 일을 그대로 적는다.
/// Enter는 첫 단추, Esc는 마지막 단추(취소)이고, Tab과 화살표로 단추를 옮겨 다닌다.
/// </summary>
internal sealed class AskDialog : CardWindow
{
    private static volatile AskDialog? _open;

    private MessageBoxResult _answer;

    /// <summary>지금 답을 기다리는 창. AI 연동이 다른 스레드에서 살핀다.</summary>
    internal static AskDialog? Open => _open;

    /// <summary>창에 적힌 글과 단추. AI에게 알려 줄 때 쓴다.</summary>
    internal string Question { get; }

    /// <summary>yes를 누르면 Yes, no를 누르면 No, 취소하면 Cancel. no를 주지 않으면 단추는 yes와 취소 두 개다.</summary>
    public static MessageBoxResult Ask(Window? owner, string title, string? detail, string yes, string? no = null, string cancel = "취소") =>
        new AskDialog(owner, title, detail, no is null
            ? [(yes, MessageBoxResult.Yes), (cancel, MessageBoxResult.Cancel)]
            : [(yes, MessageBoxResult.Yes), (no, MessageBoxResult.No), (cancel, MessageBoxResult.Cancel)]).Run();

    public static void Tell(Window? owner, string title, string detail) =>
        new AskDialog(owner, title, detail, [("확인", MessageBoxResult.OK)]).Run();

    /// <summary>글 한 줄을 받는다. problem이 까닭을 돌려주면 그 까닭을 보여 주고 닫지 않는다. 그만두면 null.</summary>
    public static string? Prompt(Window? owner, string title, string initial, string yes, Func<string, string?> problem)
    {
        var dialog = new AskDialog(owner, title, null, [(yes, MessageBoxResult.Yes), ("취소", MessageBoxResult.Cancel)]);
        var box = new TextBox { Style = (Style)dialog.FindResource("TableBarBox"), Text = initial, Margin = new Thickness(0, 14, 0, 0), ToolTip = title, MinHeight = 32 };
        var note = dialog.Words("", TextRole.DialogNote);
        note.Margin = new Thickness(0, 8, 0, 0);
        dialog.Body.Children.Insert(1, box);
        dialog.Body.Children.Insert(2, note);
        box.TextChanged += (_, _) => note.Text = problem(box.Text) ?? "";
        dialog._mayAccept = () => (note.Text = problem(box.Text) ?? "").Length == 0;
        dialog.Loaded += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
        return dialog.Run() == MessageBoxResult.Yes ? box.Text : null;
    }

    // 첫 단추를 눌러도 되는지. 글을 받을 때만 쓴다.
    private Func<bool>? _mayAccept;

    /// <summary>예상하지 못한 오류를 알린다. 앱의 창을 그리지 못할 만큼 망가졌으면 Windows 창으로라도 알린다.</summary>
    public static void TellCrash(Exception error)
    {
        const string title = "오류가 났어요";
        try
        {
            Tell(Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive), title, error.Message);
        }
        catch (Exception)
        {
            MessageBox.Show(error.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private AskDialog(Window? owner, string title, string? detail, (string Label, MessageBoxResult Answer)[] choices) : base(owner)
    {
        Title = FileAssociations.DisplayName;
        Question = $"{title}{(string.IsNullOrEmpty(detail) ? "" : $" ({detail})")} [{string.Join("] [", choices.Select(c => c.Label))}]";
        _answer = choices[^1].Answer;

        Body.Children.Add(Words(title, TextRole.DialogTitle));
        if (!string.IsNullOrEmpty(detail)) Body.Children.Add(Words(detail, TextRole.DialogText));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        KeyboardNavigation.SetDirectionalNavigation(buttons, KeyboardNavigationMode.Cycle);
        foreach (var (label, answer) in choices)
        {
            var first = buttons.Children.Count == 0;
            var button = Pill(label, first, () =>
            {
                if (first && _mayAccept?.Invoke() == false) return;
                _answer = answer;
                Close();
            });
            button.Margin = new Thickness(first ? 0 : 8, 0, 0, 0);
            button.Focusable = true;
            button.IsDefault = first;
            button.IsCancel = answer == choices[^1].Answer;
            buttons.Children.Add(button);
        }
        Body.Children.Add(buttons);
        Loaded += (_, _) => buttons.Children[0].Focus();
    }

    private MessageBoxResult Run()
    {
        var before = _open;
        _open = this;
        try
        {
            ShowDialog();
        }
        finally
        {
            _open = before;
        }
        return _answer;
    }
}
