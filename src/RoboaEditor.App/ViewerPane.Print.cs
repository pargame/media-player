using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace RoboaEditor.App;

// 인쇄. 미리보기에서 프린터와 매수 등을 정하고 [인쇄]를 누르면 바로 프린터로 보낸다.
// 사진과 문서는 쪽에 맞춰(넣은 도장도 함께), 표는 지금 시트를 여러 쪽으로 나눠 찍는다.
public partial class ViewerPane
{
    // 표가 이보다 여러 쪽이면 종이를 많이 쓰므로 인쇄하기 전에 한 번 묻는다.
    private const int ConfirmTablePages = 30;

    private CancellationTokenSource? _printing;
    private bool _previewing;

    private bool CanPrint => _kind is MediaKind.Image or MediaKind.Document or MediaKind.Table;

    private void OnPrintClick(object sender, RoutedEventArgs e) => Print();

    private async void Print()
    {
        // 인쇄는 저장된 파일로 한다. 편집기에서 고친 내용이 있으면 먼저 저장할지 묻는다.
        if (_printing is null && !ConfirmLeaveWebEditor(Print, "인쇄")) return;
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
            PrinterSetup setup;
            using (Busy("인쇄 미리보기를 준비하는 중이에요"))
            {
                job = await CreatePrintJobAsync(path);
                if (job is null) return;
                printers = await Task.Run(Printers.Load);
                var preferred = Printers.Preferred(printers)?.FullName;
                setup = await Task.Run(() => Printers.Setup(preferred));
            }

            // 프린터·방향·색·매수·쪽 범위는 미리보기에서 모두 정하고, Windows 인쇄 창은 띄우지 않는다.
            var preview = new PrintPreviewWindow(job, printers, setup) { Owner = Host };
            preview.ShowDialog();
            if (preview.Request is not { } request) return;

            var pages = job.Layout(request.Paper);
            var sheets = request.Pages.Count * request.Copies;
            if (isTable && sheets > ConfirmTablePages && MessageBox.Show(Host,
                    $"모두 {sheets:N0}장을 인쇄해요. 계속할까요?", AppTitle,
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

            _printing = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
            using var busy = Busy($"{job.Name} 인쇄하는 중이에요 · 인쇄 버튼을 다시 누르면 멈춰요");
            var count = request.Pages.Count;
            var progress = new Progress<int>(done =>
            {
                if (count > 1 && _printing is not null) ShowStatus($"인쇄하는 중이에요 · {done:N0} / {count:N0}쪽");
            });
            await Printing.PrintAsync(request, job.Name, pages.Page, progress, _printing.Token);
            _printing.Dispose();
            _printing = null;
            var amount = request.Copies > 1 ? $"{count:N0}쪽 × {request.Copies}부" : $"{count:N0}쪽";
            ShowStatus(preview.Printer is { IsVirtual: true }
                ? $"인쇄를 마쳤어요: {job.Name} ({amount})"
                : $"프린터로 보냈어요: {job.Name} ({amount})");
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
