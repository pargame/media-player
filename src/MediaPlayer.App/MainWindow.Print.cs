using System.IO;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace MediaPlayer.App;

// 인쇄. 미리보기를 먼저 띄우고, 거기서 인쇄를 고르면 프린터로 보낸다.
// 사진과 문서는 쪽에 맞춰(넣은 도장도 함께), 표는 지금 시트를 여러 쪽으로 나눠 찍는다.
public partial class MainWindow
{
    // 표가 이보다 여러 쪽이면 종이를 많이 쓰므로 인쇄하기 전에 한 번 묻는다.
    private const int ConfirmTablePages = 30;

    private CancellationTokenSource? _printing;
    private bool _previewing;

    private bool CanPrint => _kind is MediaKind.Image or MediaKind.Document or MediaKind.Table;

    private void OnPrintClick(object sender, RoutedEventArgs e) => Print();

    private async void Print()
    {
        // 인쇄하는 중에 다시 누르면 멈춘다.
        if (_printing is { } running)
        {
            running.Cancel();
            return;
        }
        if (_previewing || !CanPrint || _currentPath is not { } path) return;
        _previewing = true;
        PrintJob? job = null;
        try
        {
            var isTable = _kind == MediaKind.Table;
            IReadOnlyList<PrinterInfo> printers;
            PrintPaper paper;
            using (Busy("인쇄 미리보기를 준비하는 중이에요"))
            {
                job = await CreatePrintJobAsync(path);
                if (job is null) return;
                printers = await Task.Run(Printers.Load);
                var preferred = Printers.Preferred(printers)?.FullName;
                paper = await Task.Run(() => PrintPaper.Of(preferred));
            }

            var preview = new PrintPreviewWindow(job, printers, paper) { Owner = this };
            preview.ShowDialog();
            if (preview.Accepted is not { } dialog) return;

            // 인쇄 창에서 프린터나 용지를 바꿨을 수 있으므로 거기서 고른 종이로 다시 나눈다.
            var pages = job.Layout(PrintPaper.From(dialog));
            var indexes = dialog.PageRangeSelection switch
            {
                PageRangeSelection.UserPages => Enumerable.Range(dialog.PageRange.PageFrom - 1, dialog.PageRange.PageTo - dialog.PageRange.PageFrom + 1),
                PageRangeSelection.CurrentPage => [preview.Current],
                _ => Enumerable.Range(0, pages.Count),
            };
            var list = indexes.Where(i => i >= 0 && i < pages.Count).ToList();
            if (list.Count == 0)
            {
                ShowStatus("인쇄할 쪽이 없어요");
                return;
            }
            if (isTable && list.Count > ConfirmTablePages && MessageBox.Show(this,
                    $"{list.Count:N0}쪽을 인쇄해요. 계속할까요?", AppTitle,
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

            _printing = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
            using var busy = Busy($"{job.Name} 인쇄하는 중이에요 · 인쇄 버튼을 다시 누르면 멈춰요");
            var progress = new Progress<int>(done =>
            {
                if (list.Count > 1 && _printing is not null) ShowStatus($"인쇄하는 중이에요 · {done:N0} / {list.Count:N0}쪽");
            });
            dialog.PrintQueue.CurrentJobSettings.Description = job.Name;
            await Printing.WriteAsync(PrintQueue.CreateXpsDocumentWriter(dialog.PrintQueue), dialog.PrintTicket, list.Count,
                i => pages.Page(list[i]), progress, _printing.Token);
            _printing.Dispose();
            _printing = null;
            ShowStatus(preview.Printer is { IsVirtual: true }
                ? $"인쇄를 마쳤어요: {job.Name} ({list.Count:N0}쪽)"
                : $"프린터로 보냈어요: {job.Name} ({list.Count:N0}쪽)");
        }
        catch (OperationCanceledException)
        {
            ShowStatus("인쇄를 멈췄어요");
        }
        catch (Exception ex)
        {
            ShowStatus($"인쇄하지 못했어요: {ex.Message}");
        }
        finally
        {
            _printing?.Dispose();
            _printing = null;
            _previewing = false;
            job?.Dispose();
        }
    }

    /// <summary>지금 보고 있는 것을 인쇄할 것으로 떠 둔다. 그 뒤에 화면에서 고치거나 다른 파일을 열어도 인쇄 결과는 바뀌지 않는다.</summary>
    private async Task<PrintJob?> CreatePrintJobAsync(string path)
    {
        var name = Path.GetFileName(path);
        switch (_kind)
        {
            case MediaKind.Image when ImageView.Source is BitmapSource picture:
            {
                var stamps = CopyStamps();
                var image = stamps.Count == 0 ? picture : StampImaging.Compose(picture, stamps);
                // 사진은 화면에서 100%로 볼 때의 크기(픽셀 하나가 1/96인치)를 넘지 않게 찍는다.
                var size = new Size(image.PixelWidth, image.PixelHeight);
                return new PrintJob(name, paper =>
                {
                    var fitted = paper.WithMargin(Printing.PictureMargin);
                    return new PrintPages(1, _ => Task.FromResult(Printing.PicturePage(image, size, fitted)));
                });
            }
            case MediaKind.Document when _plugins.FindDocument(Path.GetExtension(path)) is { } renderer:
            {
                var stamps = CopyStamps();
                // 인쇄하는 동안 다른 파일을 열어도 되도록 문서를 따로 연다.
                var document = await Task.Run(() => renderer.Open(path));
                return new PrintJob(name, paper =>
                {
                    var fitted = paper.WithMargin(Printing.PictureMargin);
                    return new PrintPages(document.PageCount, async index =>
                    {
                        var size = document.GetPageSize(index);
                        var (fit, _) = Printing.Fit(size, fitted);
                        var scale = Math.Min(fit * Printing.PageDpi / 96, PageExportMaxPixels / Math.Max(size.Width, size.Height));
                        var image = await Task.Run(() => document.RenderPage(index, scale));
                        var onPage = stamps.Where(s => s.IsOn(index)).ToList();
                        return Printing.PicturePage(onPage.Count == 0 ? image : StampImaging.Compose(image, onPage), size, fitted);
                    });
                }, document);
            }
            case MediaKind.Table when _sheet is { } sheet:
            {
                CommitTableInput();
                var columns = sheet.ColumnCount;
                var rows = sheet.Rows.Select(r => (IReadOnlyList<string>)Enumerable.Range(0, columns).Select(c => r[c]).ToList()).ToList();
                var title = _table is { Sheets.Count: > 1 } ? $"{name} · {sheet.Name}" : name;
                return new PrintJob(name, paper =>
                {
                    var layout = new TablePrint(rows, title, paper.WithMargin(Printing.TableMargin));
                    return new PrintPages(layout.PageCount, index => Task.FromResult(layout.Page(index)));
                });
            }
            default:
                return null;
        }
    }

    /// <summary>인쇄하는 동안 도장을 옮겨도 결과가 바뀌지 않도록 지금 놓인 도장을 떠 둔다.</summary>
    private List<PlacedStamp> CopyStamps() => _stamps.Select(s => new PlacedStamp(s.Image)
    {
        Page = s.Page, AllPages = s.AllPages, X = s.X, Y = s.Y, Width = s.Width,
        Rotation = s.Rotation, Opacity = s.Opacity, RemoveBackground = s.RemoveBackground,
    }).ToList();
}
