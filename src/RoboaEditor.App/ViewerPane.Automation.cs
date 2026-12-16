using System.Windows;
using System.Windows.Input;

namespace RoboaEditor.App;

// AI 연동(Automation)이 탭 하나의 상태를 읽고 키를 넣는 곳. 실제 키보드·마우스는 쓰지 않는다.
public partial class ViewerPane
{
    // AI 연동이 탭에 보낸 키를 처리하는 중인지.
    private bool _automationKey;

    /// <summary>파일을 열거나 저장하거나 계산하는 것처럼 아직 끝나지 않은 일이 있는지. AI 연동이 조작한 뒤 이것이 끝나기를 기다린다.</summary>
    internal bool IsWorking => _pendingPath is not null || _webLoading || _busy.Count > 0 || (_initialPath is not null && _shown);

    /// <summary>지금 탭이 무엇을 보여 주고 무엇을 하는 중인지. AI가 다음에 할 일을 고를 수 있을 만큼만 담는다.</summary>
    internal Dictionary<string, object?> AutomationState()
    {
        var state = new Dictionary<string, object?>
        {
            ["file"] = FilePath,
            ["kind"] = _kind.ToString(),
            ["title"] = Header,
            ["unsaved"] = HasUnsavedChanges,
            ["status"] = StatusText.Text,
        };
        if (IsWorking) state["working"] = true;
        switch (_kind)
        {
            case MediaKind.Document:
                state["page"] = _document is null ? null : _page + 1;
                state["pageCount"] = _document?.PageCount;
                state["webEditor"] = _webActive ? _web?.Editor.Name : null;
                state["textEditing"] = TextEditing;
                break;
            case MediaKind.Image when ImageView.Source is System.Windows.Media.Imaging.BitmapSource photo:
                state["size"] = $"{photo.PixelWidth}x{photo.PixelHeight}";
                state["photoEditing"] = PhotoMode;
                break;
            case MediaKind.Video when _video is not null:
                state["position"] = Math.Round(_video.Position, 2);
                state["duration"] = Math.Round(_video.Duration, 2);
                state["paused"] = _video.IsPaused;
                state["speed"] = _speed;
                state["clip"] = ClipMode ? new { start = Math.Round(_clipStart, 2), end = Math.Round(_clipEnd, 2) } : null;
                break;
        }
        if (CanStamp) state["stamps"] = new { panelOpen = StampMode, placed = _stamps.Count };
        return state;
    }

    /// <summary>
    /// 키 하나를 사람이 누른 것처럼 처리한다. 창 단축키(탭 넘기기 등)는 Ctrl이 필요해 여기로 오지 않으므로 탭의 키 처리만 탄다.
    /// 처리했으면 true.
    /// </summary>
    internal bool PressKey(Key key)
    {
        if (PresentationSource.FromVisual(this) is not { } source) return false;
        var e = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.KeyDownEvent };
        // 키는 탭에 보낸 것이므로, 앞서 글을 넣은 입력 칸에 포커스가 남아 있어도 그 칸 몫으로 보지 않는다.
        _automationKey = true;
        try
        {
            HandleKey(e);
        }
        finally
        {
            _automationKey = false;
        }
        return e.Handled;
    }
}
