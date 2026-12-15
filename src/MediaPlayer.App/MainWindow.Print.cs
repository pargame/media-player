using System.IO;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MediaPlayer.App;

// 인쇄. 사진과 문서는 쪽에 맞춰(넣은 도장도 함께), 표는 지금 시트를 여러 쪽으로 나눠 찍는다.
public partial class MainWindow
{
    // 표가 이보다 여러 쪽이면 종이를 많이 쓰므로 인쇄하기 전에 한 번 묻는다.
    private const int ConfirmTablePages = 30;

    private CancellationTokenSource? _printing;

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
        if (!CanPrint || _currentPath is not { } path) return;
        var name = Path.GetFileName(path);

        var dialog = new PrintDialog();
        var pageCount = _document?.PageCount ?? 0;
        if (_kind == MediaKind.Document && pageCount > 0)
        {
            dialog.UserPageRangeEnabled = true;
            dialog.CurrentPageEnabled = true;
            dialog.MinPage = 1;
            dialog.MaxPage = (uint)pageCount;
        }
        if (dialog.ShowDialog() != true) return;

        var paper = PrintPaper.From(dialog);
        int count;
        Func<int, Task<Visual>> page;
        IDisposable? opened = null;
        try
        {
            switch (_kind)
            {
                case MediaKind.Image when ImageView.Source is BitmapSource picture:
                {
                    var stamps = CopyStamps();
                    var image = stamps.Count == 0 ? picture : StampImaging.Compose(picture, stamps);
                    // 사진은 화면에서 100%로 볼 때의 크기(픽셀 하나가 1/96인치)를 넘지 않게 찍는다.
                    var size = new Size(image.PixelWidth, image.PixelHeight);
                    var paperForPicture = paper.WithMargin(Printing.PictureMargin);
                    (count, page) = (1, _ => Task.FromResult(Printing.PicturePage(image, size, paperForPicture)));
                    break;
                }
                case MediaKind.Document when _plugins.FindDocument(Path.GetExtension(path)) is { } renderer:
                {
                    var pages = dialog.PageRangeSelection switch
                    {
                        PageRangeSelection.UserPages => Enumerable.Range(dialog.PageRange.PageFrom - 1, dialog.PageRange.PageTo - dialog.PageRange.PageFrom + 1),
                        PageRangeSelection.CurrentPage => [_page],
                        _ => Enumerable.Range(0, pageCount),
                    };
                    var stamps = CopyStamps();
                    var paperForPage = paper.WithMargin(Printing.PictureMargin);
                    // 인쇄하는 동안 다른 파일을 열어도 되도록 문서를 따로 연다.
                    var document = await Task.Run(() => renderer.Open(path));
                    opened = document;
                    var list = pages.Where(p => p >= 0 && p < document.PageCount).ToList();
                    (count, page) = (list.Count, async i =>
                    {
                        var index = list[i];
                        var size = document.GetPageSize(index);
                        var (fit, _) = Printing.Fit(size, paperForPage);
                        var scale = Math.Min(fit * Printing.PageDpi / 96, PageExportMaxPixels / Math.Max(size.Width, size.Height));
                        var image = await Task.Run(() => document.RenderPage(index, scale));
                        var onPage = stamps.Where(s => s.IsOn(index)).ToList();
                        return Printing.PicturePage(onPage.Count == 0 ? image : StampImaging.Compose(image, onPage), size, paperForPage);
                    });
                    break;
                }
                case MediaKind.Table when _sheet is { } sheet:
                {
                    CommitTableInput();
                    var columns = sheet.ColumnCount;
                    var rows = sheet.Rows.Select(r => (IReadOnlyList<string>)Enumerable.Range(0, columns).Select(c => r[c]).ToList()).ToList();
                    var title = _table is { Sheets.Count: > 1 } ? $"{name} · {sheet.Name}" : name;
                    var layout = new TablePrint(rows, title, paper.WithMargin(Printing.TableMargin));
                    if (layout.PageCount == 0)
                    {
                        ShowStatus("인쇄할 내용이 없어요");
                        return;
                    }
                    if (layout.PageCount > ConfirmTablePages && MessageBox.Show(this,
                            $"이 시트를 인쇄하면 {layout.PageCount:N0}쪽이 나와요. 인쇄할까요?", AppTitle,
                            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                    (count, page) = (layout.PageCount, i => Task.FromResult(layout.Page(i)));
                    break;
                }
                default:
                    return;
            }

            _printing = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
            using var busy = Busy($"{name} 인쇄하는 중이에요 · 인쇄 버튼을 다시 누르면 멈춰요");
            var progress = new Progress<int>(done => { if (count > 1 && _printing is not null) ShowStatus($"인쇄하는 중이에요 · {done:N0} / {count:N0}쪽"); });
            dialog.PrintQueue.CurrentJobSettings.Description = name;
            await Printing.WriteAsync(PrintQueue.CreateXpsDocumentWriter(dialog.PrintQueue), dialog.PrintTicket, count, page, progress, _printing.Token);
            _printing?.Dispose();
            _printing = null;
            ShowStatus($"프린터로 보냈어요: {name} ({count:N0}쪽)");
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
            opened?.Dispose();
        }
    }

    /// <summary>인쇄하는 동안 도장을 옮겨도 결과가 바뀌지 않도록 지금 놓인 도장을 떠 둔다.</summary>
    private List<PlacedStamp> CopyStamps() => _stamps.Select(s => new PlacedStamp(s.Image)
    {
        Page = s.Page, AllPages = s.AllPages, X = s.X, Y = s.Y, Width = s.Width,
        Rotation = s.Rotation, Opacity = s.Opacity, RemoveBackground = s.RemoveBackground,
    }).ToList();
}
