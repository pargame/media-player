using System.IO;
using System.Windows.Threading;

namespace RoboaEditor.App;

/// <summary>
/// 붙여넣기(Ctrl+V)로 여는 임시 탭. 클립보드의 글은 글 고치기로, 캡처한 그림은 사진 고치기로, 엑셀에서 복사한 칸은 표로 연다.
/// 임시 파일에 써서 열지만 아직 저장하지 않은 것으로 다루어, 저장하면 저장할 자리를 묻고 저장하지 않고 닫으면 저장할지 묻는다.
/// </summary>
public partial class ViewerPane
{
    // 붙여 넣은 내용을 써 둔 임시 파일. 사용자가 고른 자리에 저장하면 null이 된다.
    private string? _temporary;

    /// <summary>붙여 넣어 열었고 아직 어디에도 저장하지 않은 탭인지.</summary>
    public bool IsTemporary => _temporary is not null;

    /// <summary>클립보드에 든 것을 연다. 빈 탭이면 여기에, 무엇을 보고 있으면 옆의 새 탭에 연다.</summary>
    private void PasteFromClipboard()
    {
        switch (PastedFiles.Read())
        {
            case null:
                ShowStatus("다른 프로그램이 클립보드를 쓰고 있어요. 잠시 뒤 다시 붙여 넣어 주세요");
                break;
            case { Files: { } files }:
                OpenFromUser(files);
                break;
            case { Path: { } path }:
                if (!IsEmpty && Shell is { } shell) shell.OpenPasted(path, this);
                else _ = OpenPastedAsync(path);
                break;
            default:
                ShowStatus("붙여 넣을 글이나 그림이 없어요");
                break;
        }
    }

    /// <summary>붙여 넣은 내용을 써 둔 임시 파일을 열고 바로 고칠 수 있게 한다.</summary>
    internal async Task OpenPastedAsync(string path)
    {
        // 탭이 화면에 놓여 크기가 정해진 뒤에 연다.
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        await OpenAsync(path);
        if (_released || !string.Equals(_currentPath, path, StringComparison.OrdinalIgnoreCase))
        {
            PastedFiles.Delete(path);
            return;
        }
        _temporary = path;
        if (_kind == MediaKind.Document)
        {
            await SetTextEditingAsync(true);
            TextEditBox.Focus();
        }
        else if (_kind == MediaKind.Image) ShowPhotoPanel(true);
        UpdateSaveUi();
    }

    /// <summary>저장했거나 다른 파일로 넘어가 임시 파일을 더 보여 주지 않으면 지운다.</summary>
    private void SettleTemporary()
    {
        // 임시 폴더 안에 다른 이름으로 저장했으면 아직 임시 탭이다.
        if (_temporary is not { } path || PastedFiles.IsPasted(_currentPath) && !_released) return;
        _temporary = null;
        PastedFiles.Delete(path);
    }

    /// <summary>임시 탭을 저장할 때 처음 보여 줄 자리. 임시 폴더 대신 문서 폴더(사진은 사진 폴더)에 붙여 넣은 이름 그대로 둔다.</summary>
    private string? TemporarySavePath(string extension) => _temporary is not { } path ? null
        : ImageFiles.UniquePath(Path.Combine(
            Environment.GetFolderPath(_kind == MediaKind.Image ? Environment.SpecialFolder.MyPictures : Environment.SpecialFolder.MyDocuments),
            Path.GetFileNameWithoutExtension(path) + extension));

    /// <summary>임시 탭의 저장. 늘 저장할 것이 있고, 원본이 없으므로 저장할 자리부터 묻는다.</summary>
    private Edits Temporary(Edits edits) => edits with
    {
        IsDirty = () => true,
        Save = async target => (target ?? await edits.PickPath()) is { } path && await edits.Save(path),
        Ask = () => AskDialog.Ask(Host, "붙여 넣은 내용을 저장할까요?", "저장하지 않으면 붙여 넣은 내용이 사라져요.", "저장", "저장 안 함"),
    };
}
