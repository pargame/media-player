using System.IO;
using System.Windows;
using System.Windows.Input;
using RoboaEditor.Core;

namespace RoboaEditor.App;

/// <summary>
/// 웹 편집기(한글 편집기 등)로 문서를 여는 부분. 편집기가 있는 형식은 열자마자 편집기로 보여 주고 바로 고치게 한다.
/// 쪽으로 그린 보기(_document)도 함께 열어 두어서 인쇄, 다른 형식으로 저장, 도장은 저장된 파일로 그대로 한다.
/// 편집기를 띄우지 못하면 쪽으로 그린 보기로 연다.
/// </summary>
public partial class ViewerPane
{
    private WebEditorView? _web;
    // 지금 파일을 편집기로 보고 있는지.
    private bool _webActive;
    private bool _webDirty;
    private bool _webSaving;
    // 편집기에 파일을 넣는 중인지. 다 들어가기 전에는 문서를 읽거나 고칠 수 없다.
    private bool _webLoading;

    /// <summary>편집기로 파일을 연다. 열었으면 true, 띄우지 못했으면 false이고 그때는 쪽으로 그린 보기를 쓴다.</summary>
    private async Task<bool> ShowWebEditorAsync(WebEditor editor, string path, int version)
    {
        try
        {
            if (_web is not null && _web.Editor != editor)
            {
                WebEditorSlot.Content = null;
                _web.Dispose();
                _web = null;
            }
            if (_web is null)
            {
                _web = new WebEditorView(editor);
                _web.DirtyChanged += dirty =>
                {
                    if (!_webActive || _webDirty == dirty) return;
                    _webDirty = dirty;
                    UpdateTextEditUi();
                };
                _web.KeyPressed += (key, modifiers) => HandleWebEditorKey(key, modifiers);
                WebEditorSlot.Content = _web.Element;
            }
            // 엔진이 창 크기를 알아야 그릴 수 있으므로 자리는 잡아 두고, 다 열릴 때까지는 여는 중 화면 아래에 숨겨 둔다.
            WebEditorSlot.Visibility = Visibility.Visible;
            WebEditorSlot.Opacity = 0;
            _webLoading = true;
            await _web.LoadAsync(path);
            if (version != _openVersion) return true;
            _webActive = true;
            _webDirty = false;
            UpdateWebEditorSurface();
            UpdateTextEditUi();
            if (!Automation.AutomationTools.SuppressFocus) _web.Focus();
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (version == _openVersion) ShowStatus($"{editor.Name}를 띄우지 못해 보기 화면으로 열었어요: {ex.Message}");
            _webActive = false;
            UpdateWebEditorSurface();
            return false;
        }
        finally
        {
            if (version == _openVersion) _webLoading = false;
        }
    }

    /// <summary>편집기를 치운다. 다른 파일을 띄우기 직전에 부른다. 같은 탭에서 다시 쓰도록 화면은 남겨 둔다.</summary>
    private void ClearWebEditor()
    {
        _webActive = false;
        _webDirty = false;
        _webLoading = false;
        UpdateWebEditorSurface();
    }

    /// <summary>편집기와 쪽으로 그린 보기 가운데 무엇을 보일지 맞춘다. 도장을 넣는 동안에는 쪽 보기를 쓴다.</summary>
    private void UpdateWebEditorSurface()
    {
        var showEditor = _webActive && !StampMode;
        WebEditorSlot.Visibility = showEditor ? Visibility.Visible : Visibility.Collapsed;
        WebEditorSlot.Opacity = 1;
        PageHost.Visibility = showEditor ? Visibility.Collapsed : Visibility.Visible;
        if (!showEditor) PageHost.Opacity = 1;
        // 편집기로 열었던 문서는 아직 쪽을 그리지 않았으므로 쪽 보기로 바꿀 때 그린다.
        if (!showEditor && _kind == MediaKind.Document && ImageView.Source is null) _ = RenderPageAsync();
    }

    /// <summary>편집기의 문서를 원래 형식으로 원래 파일에 저장한다. 저장했으면 true.</summary>
    private async Task<bool> SaveWebEditorAsync()
    {
        if (!_webActive || _web is null || _currentPath is not { } path || _webSaving) return false;
        _webSaving = true;
        try
        {
            var bytes = await _web.ExportAsync(_web.Editor.FormatOf(path));
            if (path != _currentPath) return false;
            await Task.Run(() => AtomicFile.Write(path, stream => stream.Write(bytes)));
            await _web.NotifySavedAsync(path);
            _webDirty = false;
            UpdateTextEditUi();
            ShowStatus("저장했어요");
            // 인쇄·변환·도장이 저장한 내용을 쓰도록 쪽 보기도 새로 연다.
            await ReloadDocumentAsync();
            FinishDraft();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
                                       or TaskCanceledException)
        {
            MessageBox.Show(Host, $"저장하지 못했어요: {ex.Message}", AppTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        finally
        {
            _webSaving = false;
        }
    }

    /// <summary>
    /// 편집기에서 고친 내용을 두고 넘어가기 전에 저장할지 묻는다. 계속해도 되면 true.
    /// 저장하기로 하면 저장이 끝난 뒤 retry로 다시 시작하고 지금은 false를 돌려준다.
    /// </summary>
    private bool ConfirmLeaveWebEditor(Action retry, string? action = null)
    {
        if (!_webActive || !_webDirty || _currentPath is null) return true;
        var question = action is null
            ? LeaveQuestion(_currentPath)
            : $"{Path.GetFileName(_currentPath)}에서 고친 내용을 저장한 다음 {action}할까요?\n[아니요]를 누르면 저장된 파일로 {action}해요.";
        var answer = MessageBox.Show(Host, question, AppTitle, MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        switch (answer)
        {
            case MessageBoxResult.Yes:
                _ = SaveThenAsync(retry);
                return false;
            case MessageBoxResult.No:
                // 넘어가면 편집기의 고친 내용은 버리므로 표시도 지운다. 인쇄처럼 그 자리에 남는 일이면 표시를 그대로 둔다.
                if (action is null) _webDirty = false;
                return true;
            default:
                return false;
        }
    }

    private async Task SaveThenAsync(Action retry)
    {
        if (await SaveWebEditorAsync()) retry();
    }

    /// <summary>편집기를 보고 있을 때의 키. 처리했으면 true. 편집기 안에서 누른 키도 여기로 온다.</summary>
    private bool HandleWebEditorKey(Key key, ModifierKeys modifiers)
    {
        var control = modifiers.HasFlag(ModifierKeys.Control);
        switch (key)
        {
            case Key.S when control: _ = _draft ? SaveDraftAsync(null) : SaveWebEditorAsync(); return true;
            case Key.O when control: ShowOpenDialog(); return true;
            case Key.P when control: Print(); return true;
            case Key.F11: RequestFullscreen(); return true;
            case Key.Escape when _fullscreen: RequestFullscreen(); return true;
            default: return Shell?.HandleShortcut(key, modifiers) == true;
        }
    }
}
