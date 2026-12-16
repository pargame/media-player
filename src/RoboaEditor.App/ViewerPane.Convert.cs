using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;
using RoboaEditor.Core;
using Microsoft.Win32;

namespace RoboaEditor.App;

/// <summary>"다른 형식으로 저장" 메뉴와 변환 작업.</summary>
public partial class ViewerPane
{
    private void ShowSaveMenu()
    {
        if (_kind == MediaKind.None || _currentPath is null || _converting) return;
        // 다른 형식으로 저장은 저장된 파일로 한다. 편집기에서 고친 내용이 있으면 먼저 저장할지 묻는다.
        if (!ConfirmLeaveWebEditor(ShowSaveMenu, "다른 형식으로 저장") || !PhotoSettled(ShowSaveMenu)) return;
        Shell?.ShowMenu(BuildSaveMenu(_currentPath).ToList());
    }

    /// <summary>
    /// 창 메뉴의 파일 항목. 지금 탭에서 할 수 있는 저장·다른 형식으로 저장·인쇄만 담는다.
    /// 고치는 중인 글은 저장된 파일을 바꿔 쓰는 일과 섞이지 않게 저장만 둔다.
    /// </summary>
    public IEnumerable<Control> FileMenuItems()
    {
        if (_draft)
        {
            foreach (var item in DraftMenuItems()) yield return item;
            yield break;
        }
        var editor = _webActive && !StampMode;
        if (_kind == MediaKind.Table)
        {
            yield return Item("저장", () => _ = SaveTableAsync(), gesture: "Ctrl+S");
            yield return Item("다른 이름으로 저장", SaveTableAs, gesture: "Ctrl+Shift+S");
        }
        else
        {
            if (editor) yield return Item("저장", () => _ = SaveWebEditorAsync(), _webDirty, "Ctrl+S");
            else if (TextEditing) yield return Item("저장", () => SaveText(), _textDirty, "Ctrl+S");
            else if (PhotoMode || PhotoUnsaved)
            {
                yield return Item("저장", () => _ = SavePhotoFromUserAsync(false), PhotoUnsaved, "Ctrl+S");
                yield return Item("다른 이름으로 저장", () => _ = SavePhotoFromUserAsync(true), gesture: "Ctrl+Shift+S");
            }
            if (_kind != MediaKind.None && _currentPath is not null && !TextEditing)
                yield return Item("다른 형식으로 저장", ShowSaveMenu, !_converting, editor || PhotoMode ? null : "Ctrl+S");
        }
        if (CanPrint && !TextEditing) yield return Item("인쇄", Print, gesture: "Ctrl+P");
    }

    private IEnumerable<Control> BuildSaveMenu(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (_stamps.Count > 0 && CanStamp)
        {
            yield return Item(_kind == MediaKind.Document ? "도장 찍은 PDF로 저장" : "도장 찍은 그림 저장", () => SaveStamped());
            yield return new Separator();
        }
        switch (_kind)
        {
            case MediaKind.Video when _plugins.FindEncoder(extension) is { } encoder:
                if (CanClip) yield return Item("구간 잘라 GIF·MP4로 저장", () => ShowClipPanel(true));
                if (extension != ".mp4") yield return Item("전체를 MP4로 저장", () => ConvertVideo(encoder, path, EncodeFormat.Mp4, 0, null));
                break;

            case MediaKind.Image:
                if (_frames is not null && _plugins.FindEncoder(extension) is { } gifEncoder)
                    yield return Item("MP4로 저장", () => ConvertVideo(gifEncoder, path, EncodeFormat.Mp4, 0, null));
                if (ImageView.Source is BitmapSource image)
                {
                    if (extension is not (".jpg" or ".jpeg")) yield return Item("JPG로 저장", () => SaveImage(image, path, ".jpg"));
                    if (extension != ".png") yield return Item("PNG로 저장", () => SaveImage(image, path, ".png"));
                    // PDF는 저장된 파일로 만들므로, 고치는 중인 사진은 저장한 뒤에 한다.
                    if (PhotoUnsaved) break;
                    yield return new Separator();
                    yield return Item("PDF로 저장 · 이 사진", () => SaveImagesAsPdf(path, [path]));
                }
                var photos = GetSiblings().Files;
                if (photos.Count > 1)
                    yield return Item($"PDF로 저장 · 폴더의 사진 {photos.Count}장", () => SaveImagesAsPdf(path, photos));
                break;

            case MediaKind.Document when _plugins.FindDocument(extension) is { } renderer && _document is { } document:
                var page = _page;
                yield return Item($"{page + 1}쪽을 PNG로 저장", () => SavePages(renderer, path, [page], ".png"));
                yield return Item($"{page + 1}쪽을 JPG로 저장", () => SavePages(renderer, path, [page], ".jpg"));
                if (document.PageCount > 1)
                    yield return Item($"모든 쪽을 PNG로 저장 · {document.PageCount}쪽",
                        () => SavePages(renderer, path, Enumerable.Range(0, document.PageCount).ToList(), ".png"));
                if (extension != ".pdf")
                {
                    yield return new Separator();
                    yield return Item("PDF로 저장", () => SaveDocumentAsPdf(renderer, path));
                }
                foreach (var converter in _plugins.FindConverters(extension))
                    yield return Item($"{converter.TargetName}로 저장", () => SaveConverted(converter, path));
                break;

            case MediaKind.Table:
                yield return Item("저장", () => _ = SaveTableAsync(), gesture: "Ctrl+S");
                yield return Item("다른 이름으로 저장", SaveTableAs, gesture: "Ctrl+Shift+S");
                break;
        }
    }

    /// <summary>메뉴 항목. 단축키(gesture)는 글자 뒤에 붙이지 않고 메뉴 오른쪽 칸에 따로 보인다.</summary>
    private static MenuItem Item(object header, Action action, bool enabled = true, string? gesture = null)
    {
        var item = new MenuItem { Header = header, IsEnabled = enabled, InputGestureText = gesture ?? "" };
        item.Click += (_, _) => action();
        return item;
    }

    private void ConvertVideo(IVideoEncoder encoder, string source, EncodeFormat format, double start, double? duration,
        int? fps = null, int? width = null)
    {
        var (extension, description) = format == EncodeFormat.Gif ? (".gif", "GIF 움짤") : (".mp4", "MP4 동영상");
        if (AskSavePath(source, extension, description) is not { } output) return;
        if (string.Equals(Path.GetFullPath(output), Path.GetFullPath(source), StringComparison.OrdinalIgnoreCase))
        {
            ShowStatus("원본과 다른 이름으로 저장해 주세요");
            return;
        }
        var name = extension.TrimStart('.').ToUpperInvariant();
        _ = RunConversionAsync($"{name}로 바꾸는 중", $"{name}로 바꾸지 못했어요", async (progress, token) =>
        {
            await encoder.EncodeAsync(new EncodeRequest(source, output, format, start, duration, fps, width), progress, token);
            return $"저장했어요: {Path.GetFileName(output)}";
        });
    }

    private void SaveImage(BitmapSource image, string source, string extension)
    {
        var description = extension == ".jpg" ? "JPG 사진" : "PNG 사진";
        if (AskSavePath(source, extension, description) is not { } output) return;
        _ = RunConversionAsync("저장하는 중", "저장하지 못했어요", async (_, _) =>
        {
            await Task.Run(() => ImageFiles.Save(image, output));
            return $"저장했어요: {Path.GetFileName(output)}";
        });
    }

    private void SaveImagesAsPdf(string source, IReadOnlyList<string> files)
    {
        if (AskSavePath(source, ".pdf", "PDF 문서") is not { } output) return;
        var decoders = files.Select(f => _plugins.FindImage(Path.GetExtension(f))).ToList();
        _ = RunConversionAsync("PDF로 묶는 중", "PDF로 묶지 못했어요", (progress, token) => Task.Run(() =>
        {
            var skipped = 0;
            try
            {
                using (var writer = new PdfWriter(output))
                {
                    for (var i = 0; i < files.Count; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            var image = (BitmapSource)decoders[i]!.Decode(files[i]);
                            writer.AddJpegPage(ImageFiles.EncodeJpeg(image), image.PixelWidth, image.PixelHeight);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            skipped++;
                        }
                        progress.Report((i + 1.0) / files.Count);
                    }
                }
            }
            catch
            {
                File.Delete(output);
                throw;
            }
            var done = $"저장했어요: {Path.GetFileName(output)}";
            return skipped == 0 ? done : $"{done} (열지 못한 사진 {skipped}장은 뺐어요)";
        }, token));
    }

    private void SavePages(IDocumentRenderer renderer, string source, IReadOnlyList<int> pages, string extension)
    {
        string folder;
        Func<int, string> target;
        if (pages.Count == 1)
        {
            var description = extension == ".jpg" ? "JPG 사진" : "PNG 사진";
            if (AskSavePath(source, extension, description, $"-{pages[0] + 1}쪽") is not { } output) return;
            folder = Path.GetDirectoryName(output)!;
            target = _ => output;
        }
        else
        {
            var dialog = new OpenFolderDialog { Title = "쪽 사진을 저장할 폴더", InitialDirectory = Path.GetDirectoryName(source) };
            if (dialog.ShowDialog(Host) != true) return;
            folder = dialog.FolderName;
            var name = Path.GetFileNameWithoutExtension(source);
            target = page => ImageFiles.UniquePath(Path.Combine(folder, $"{name}-{page + 1:D3}{extension}"));
        }

        // 화면에 열린 문서와 따로 열어서, 저장하는 동안 다른 파일로 넘어가도 영향을 받지 않게 한다.
        _ = RunConversionAsync("쪽을 저장하는 중", "쪽을 저장하지 못했어요", (progress, token) => Task.Run(() =>
        {
            using var document = renderer.Open(source);
            string? last = null;
            for (var i = 0; i < pages.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var size = document.GetPageSize(pages[i]);
                var scale = Math.Min(PageExportScale, PageExportMaxPixels / Math.Max(size.Width, size.Height));
                last = target(pages[i]);
                ImageFiles.Save(document.RenderPage(pages[i], scale), last);
                progress.Report((i + 1.0) / pages.Count);
            }
            return pages.Count == 1 ? $"저장했어요: {Path.GetFileName(last)}" : $"{pages.Count}쪽을 저장했어요: {folder}";
        }, token));
    }

    // 쪽마다 사진으로 그려 넣으므로 PDF에서 글자를 고르거나 찾을 수는 없다.
    private void SaveDocumentAsPdf(IDocumentRenderer renderer, string source)
    {
        if (AskSavePath(source, ".pdf", "PDF 문서") is not { } output) return;
        _ = RunConversionAsync("PDF로 바꾸는 중", "PDF로 바꾸지 못했어요", (progress, token) => Task.Run(() =>
        {
            try
            {
                using var document = renderer.Open(source);
                using var writer = new PdfWriter(output);
                for (var i = 0; i < document.PageCount; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var size = document.GetPageSize(i);
                    var scale = Math.Min(PageExportScale, PageExportMaxPixels / Math.Max(size.Width, size.Height));
                    var image = document.RenderPage(i, scale);
                    writer.AddJpegPage(ImageFiles.EncodeJpeg(image), image.PixelWidth, image.PixelHeight, size);
                    progress.Report((i + 1.0) / document.PageCount);
                }
            }
            catch
            {
                File.Delete(output);
                throw;
            }
            return $"저장했어요: {Path.GetFileName(output)}";
        }, token));
    }

    /// <summary>다른 문서 형식으로 바꿔 저장하고, 바꾼 문서를 탭으로 연다(바꾼 형식으로 고치려는 경우가 많다).</summary>
    private void SaveConverted(IDocumentConverter converter, string source)
    {
        if (AskSavePath(source, converter.TargetExtension, converter.TargetName) is not { } output) return;
        _ = RunConversionAsync($"{converter.TargetName}로 바꾸는 중", "바꾸지 못했어요", async (progress, token) =>
        {
            await converter.ConvertAsync(source, output, progress, token);
            Shell?.OpenFiles([output], this);
            return $"저장하고 새 탭으로 열었어요: {Path.GetFileName(output)}";
        });
    }

    private string? AskSavePath(string source, string extension, string description, string suffix = "")
    {
        var folder = Path.GetDirectoryName(source)!;
        var suggested = ImageFiles.UniquePath(Path.Combine(folder, Path.GetFileNameWithoutExtension(source) + suffix + extension));
        var dialog = new SaveFileDialog
        {
            InitialDirectory = folder,
            FileName = Path.GetFileName(suggested),
            Filter = $"{description}|*{extension}",
            DefaultExt = extension,
            AddExtension = true,
        };
        return dialog.ShowDialog(Host) == true ? dialog.FileName : null;
    }

    /// <summary>변환은 한 번에 하나만 돌리고, 진행률과 결과를 아래 상태 줄에 보여 준다.</summary>
    private async Task RunConversionAsync(string busyText, string failText,
        Func<IProgress<double>, CancellationToken, Task<string>> work)
    {
        _converting = true;
        ClipSaveButton.IsEnabled = false;
        ShowStatus($"{busyText}…");
        var progress = new Progress<double>(p => ShowStatus($"{busyText}… {p:P0}"));
        try
        {
            ShowStatus(await work(progress, _closing.Token));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ShowStatus($"{failText}: {ex.Message}");
        }
        finally
        {
            _converting = false;
            ClipSaveButton.IsEnabled = true;
        }
    }
}
