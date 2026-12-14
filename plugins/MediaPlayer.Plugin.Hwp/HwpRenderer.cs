using System.IO;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MediaPlayer.Core;

namespace MediaPlayer.Plugin.Hwp;

/// <summary>
/// 한글 문서(HWP 5.0, HWPX)를 직접 읽어 쪽으로 나눠 그린다. 한글 프로그램 없이 글자·표·그림을 보여 주는 것이 목적이라
/// 쪽 경계와 글꼴은 원본과 다를 수 있다.
/// </summary>
public sealed class HwpRenderer : IDocumentRenderer
{
    public string Name => "한글 문서 읽기";

    public IReadOnlyCollection<string> Extensions { get; } = [".hwp", ".hwpx"];

    public IDocument Open(string path)
    {
        var sections = Path.GetExtension(path).Equals(".hwpx", StringComparison.OrdinalIgnoreCase)
            ? HwpxReader.Read(path)
            : HwpReader.Read(path);
        if (sections.Count == 0) throw new InvalidDataException("문서에 본문이 없어요");
        return new LaidOutDocument(sections);
    }

    /// <summary>
    /// FlowDocument는 만든 스레드에서만 다룰 수 있으므로 문서마다 STA 스레드를 하나 두고 모든 일을 그 스레드에 맡긴다.
    /// </summary>
    private sealed class LaidOutDocument : IDocument
    {
        private readonly Dispatcher _dispatcher;
        private readonly List<(DocumentPaginator Paginator, int Index, Size Size, Brush Background)> _pages = [];

        public LaidOutDocument(List<DocSection> sections)
        {
            using var ready = new ManualResetEventSlim();
            Dispatcher? dispatcher = null;
            var thread = new Thread(() =>
            {
                dispatcher = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
            })
            { IsBackground = true, Name = "hwp layout" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait();
            _dispatcher = dispatcher!;

            try
            {
                _dispatcher.Invoke(() =>
                {
                    foreach (var section in sections)
                    {
                        var document = FlowBuilder.Build(section);
                        var paginator = ((IDocumentPaginatorSource)document).DocumentPaginator;
                        var size = new Size(section.Page.Width, section.Page.Height);
                        paginator.PageSize = size;
                        paginator.ComputePageCount();
                        var background = FlowBuilder.PageBackground(section.Background);
                        for (var i = 0; i < paginator.PageCount; i++) _pages.Add((paginator, i, size, background));
                    }
                });
            }
            catch
            {
                _dispatcher.InvokeShutdown();
                throw;
            }
        }

        public int PageCount => _pages.Count;

        public Size GetPageSize(int index) => _pages[index].Size;

        public BitmapSource RenderPage(int index, double scale) => _dispatcher.Invoke(() =>
        {
            var (paginator, pageIndex, size, pageBackground) = _pages[index];
            using var page = paginator.GetPage(pageIndex);
            var bitmap = new RenderTargetBitmap(
                Math.Max(1, (int)Math.Round(size.Width * scale)), Math.Max(1, (int)Math.Round(size.Height * scale)),
                96 * scale, 96 * scale, PixelFormats.Pbgra32);
            var background = new DrawingVisual();
            using (var dc = background.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(size));
                dc.DrawRectangle(pageBackground, null, new Rect(size));
            }
            bitmap.Render(background);
            bitmap.Render(page.Visual);
            bitmap.Freeze();
            return (BitmapSource)bitmap;
        });

        public void Dispose() => _dispatcher.InvokeShutdown();
    }
}
