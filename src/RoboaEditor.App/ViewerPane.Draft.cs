using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RoboaEditor.App.Automation;

namespace RoboaEditor.App;

/// <summary>
/// AI가 고친 편집본 탭. AI가 파일을 고치면 보던 탭은 그대로 두고, 같은 파일을 보이지 않는 자리에서 열어 고친 다음 저장하지 않은 채 새 탭으로 띄운다.
/// 원본에 저장할지, 새 파일로 저장할지, 버릴지는 사용자가 조작 막대의 단추로 정한다. 저장하면 보통 탭이 된다.
/// </summary>
public partial class ViewerPane
{
    private const string DraftMark = "편집본 · ";

    private bool _draft;
    // 닫으면서 저장하는 중인지. 이때는 원본을 보던 탭을 닫지 않고 새 내용으로 바꿔 둔다.
    private bool _leavingDraft;

    /// <summary>아직 저장하지 않은 편집본인지.</summary>
    public bool IsDraft => _draft;

    /// <summary>AI의 고치기를 이 탭에 바로 넣을지. 편집본이거나 사람이 이미 고치고 있던 탭이면 이어서 고치고, 아니면 편집본을 새로 만든다.</summary>
    private bool EditsHere => _draft || HasUnsavedChanges || TextEditing || PhotoMode;

    private Task<T> EditAsync<T>(Func<ViewerPane, Task<T>> edit) =>
        EditsHere || Shell is not { } shell ? edit(this) : shell.EditInDraftAsync(this, edit);

    /// <summary>source가 보던 파일을 편집본으로 연다. 보던 시트와 쪽, AI가 사진에서 짚어 둔 자리도 이어받는다.</summary>
    internal async Task OpenDraftAsync(ViewerPane source)
    {
        var path = source._currentPath!;
        // 화면에 놓여 크기가 정해진 뒤에 연다.
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        await OpenAsync(path);
        if (_released) throw new EditException("창이 닫혀서 고치지 않았어요");
        if (_kind != source._kind || _currentPath is null) throw new EditException($"편집본을 만들지 못했어요. {StatusText.Text}".TrimEnd());
        _draft = true;
        _page = source._page;
        if (_table is { } table && source._sheet is { } sheet && sheet.Index < table.Sheets.Count) ShowSheet(table.Sheets[sheet.Index]);
        if (source._photo is { } seen)
        {
            var layout = StartPhoto().Layout;
            foreach (var (id, view) in source._photoViews)
                if (view.Layout == seen.Layout) _photoViews[id] = view with { Layout = layout };
            _photoViewCount = source._photoViewCount;
        }
        UpdateDraftUi();
    }

    internal IDisposable BusyDrafting() => Busy("AI가 고치는 중이에요");

    private void UpdateDraftUi()
    {
        DraftActions.Visibility = _draft ? Visibility.Visible : Visibility.Collapsed;
        PrevFileButton.Visibility = NextFileButton.Visibility = _draft ? Visibility.Collapsed : Visibility.Visible;
        var table = _kind == MediaKind.Table;
        SaveTableButton.Visibility = table && !_draft ? Visibility.Visible : Visibility.Collapsed;
        AddRowButton.Visibility = AddColumnButton.Visibility = table && !_draft ? Visibility.Visible : Visibility.Collapsed;
        ShowTextPreview(_textDocument is not null && _previewFormat is not null);
        UpdateTextEditUi();
        HeaderChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>편집본을 저장한다. overwrite가 true면 원본에, false면 새 파일에, null이면 어느 쪽인지 묻는다.</summary>
    private async Task<bool> SaveDraftAsync(bool? overwrite)
    {
        if (!_draft || _currentPath is not { } path) return false;
        _leavingDraft = false;
        if (overwrite is null)
        {
            var answer = AskDialog.Ask(Host, $"{Path.GetFileName(path)} 원본에 저장할까요?", "새 파일로 저장하면 원본은 그대로 남아요.", "원본에 저장", "새 파일로 저장");
            if (answer == MessageBoxResult.Cancel) return false;
            overwrite = answer == MessageBoxResult.Yes;
        }
        if (_kind == MediaKind.Image)
        {
            if (overwrite == true) _overwriteAccepted = path;
            return await SavePhotoFromUserAsync(overwrite == false);
        }
        if (_kind == MediaKind.Table)
        {
            CommitTableInput();
            if (overwrite == true) return await SaveTableAsync();
            return AskTableSavePath(_table!.SaveExtension ?? Path.GetExtension(path)) is { } table && await SaveTableAsync(table);
        }
        if (overwrite == false)
        {
            var extension = Path.GetExtension(path);
            if (AskSavePath(path, extension, $"{extension.TrimStart('.').ToUpperInvariant()} 문서", "-편집") is not { } target) return false;
            _currentPath = target;
        }
        var saved = _webActive ? await SaveWebEditorAsync() : SaveText();
        if (!saved) _currentPath = path;
        return saved;
    }

    /// <summary>저장을 마칠 때마다 부른다. 편집본이었으면 보통 탭으로 바꾸고, 같은 파일의 저장 전 내용을 보여 주던 탭을 정리한다.</summary>
    private void FinishDraft()
    {
        if (!_draft || _currentPath is not { } path) return;
        _draft = false;
        Shell?.SettleSavedDraft(this, path, _leavingDraft);
        UpdateDraftUi();
        UpdateNavigationButtons();
        // 글은 고치는 화면을 닫고 저장한 파일을 보여 준다.
        if (TextEditing && !_leavingDraft) _ = SetTextEditingAsync(false);
    }

    /// <summary>다른 탭에서 저장한 새 내용으로 다시 연다.</summary>
    internal void ReloadSaved()
    {
        if (!HasUnsavedChanges && !TextEditing && _currentPath is { } path) OpenFile(path);
    }

    /// <summary>편집본의 원문 칸을 펴거나 접는다. 미리보기가 없는 형식은 늘 원문이 보이므로 할 일이 없다.</summary>
    private void ShowDraftSource(bool show)
    {
        _draftSource = show;
        ShowTextPreview(_textDocument is not null && _previewFormat is not null);
        RefreshPins();
        if (show) TextEditBox.Focus();
    }

    /// <summary>고친 내용을 두고 닫거나 넘어가기 전에 저장할지 묻는다.</summary>
    private MessageBoxResult AskLeave(string path) => _draft
        ? AskDialog.Ask(Host, $"{Path.GetFileName(path)} 편집본을 저장할까요?", "저장하지 않으면 편집본은 사라지고 원본은 그대로 있어요.", "원본에 저장", "저장 안 함")
        : AskDialog.Ask(Host, $"{Path.GetFileName(path)}에서 고친 내용을 저장할까요?", "저장하지 않으면 고친 내용이 사라져요.", "저장", "저장 안 함");

    private IEnumerable<Control> DraftMenuItems()
    {
        yield return Item("원본에 저장", () => _ = SaveDraftAsync(true));
        yield return Item("새 파일로 저장", () => _ = SaveDraftAsync(false));
        yield return Item("편집본 버리기", () => Shell?.DiscardDraft(this));
    }

    private void OnDraftOverwriteClick(object sender, RoutedEventArgs e) => _ = SaveDraftAsync(true);
    private void OnDraftSaveAsClick(object sender, RoutedEventArgs e) => _ = SaveDraftAsync(false);
    private void OnDraftDiscardClick(object sender, RoutedEventArgs e) => Shell?.DiscardDraft(this);
}
