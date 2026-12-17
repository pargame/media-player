using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RoboaEditor.Core;

namespace RoboaEditor.Plugin.Documents;

/// <summary>
/// FlowDocument는 만든 스레드에서만 다룰 수 있으므로 문서마다 STA 스레드를 하나 두고 모든 일을 그 스레드에 맡긴다.
/// </summary>
internal sealed class LaidOutDocument : IDocument
{
    private readonly Dispatcher _dispatcher;
    private readonly List<(DocumentPaginator Paginator, int Index, Size Size, Brush Background, DocSection Section, List<FlowBuilder.Overlay> Overlays)> _pages = [];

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
        { IsBackground = true, Name = "document layout" };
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
                    var overlays = new List<FlowBuilder.Overlay>();
                    var document = FlowBuilder.Build(section, overlays);
                    var paginator = ((IDocumentPaginatorSource)document).DocumentPaginator;
                    var size = new Size(section.Page.Width, section.Page.Height);
                    paginator.PageSize = size;
                    paginator.ComputePageCount();
                    var background = FlowBuilder.PageBackground(section.Background);
                    for (var i = 0; i < paginator.PageCount; i++) _pages.Add((paginator, i, size, background, section, overlays));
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
        var (paginator, pageIndex, size, pageBackground, section, overlays) = _pages[index];
        // 쪽 번호는 구역을 넘어 이어서 센다.
        var number = index + 1;
        using var page = paginator.GetPage(pageIndex);
        var placed = Place(overlays, page.Visual, section.Page, 0);
        var bitmap = new RenderTargetBitmap(
            Math.Max(1, (int)Math.Round(size.Width * scale)), Math.Max(1, (int)Math.Round(size.Height * scale)),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var dc = background.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(size));
            dc.DrawRectangle(pageBackground, null, new Rect(size));
            DrawAreas(dc, section, number, scale);
            foreach (var (item, at) in placed.Where(p => p.Item.Placement.Wrap == ObjectWrap.BehindText)) FlowBuilder.DrawOverlay(dc, item, at, scale);
            DrawPageNumber(dc, section, number, scale);
        }
        bitmap.Render(background);
        bitmap.Render(page.Visual);
        var front = new DrawingVisual();
        using (var dc = front.RenderOpen())
        {
            foreach (var (item, at) in placed.Where(p => p.Item.Placement.Wrap == ObjectWrap.InFrontOfText)) FlowBuilder.DrawOverlay(dc, item, at, scale);
        }
        bitmap.Render(front);
        bitmap.Freeze();
        return (BitmapSource)bitmap;
    });

    /// <summary>머리말은 머리말 영역 위쪽에, 꼬리말은 꼬리말 영역 위쪽에 그린다. 홀짝 쪽 전용이 있으면 그것을 쓴다.</summary>
    private static void DrawAreas(DrawingContext dc, DocSection section, int number, double scale)
    {
        var page = section.Page;
        var parity = number % 2 == 0 ? PageParity.Even : PageParity.Odd;
        foreach (var isHeader in new[] { true, false })
        {
            var area = section.Areas.FirstOrDefault(a => a.IsHeader == isHeader && a.Parity == parity)
                       ?? section.Areas.FirstOrDefault(a => a.IsHeader == isHeader && a.Parity == PageParity.Both);
            if (area is null || area.Blocks.Count == 0) continue;
            var top = isHeader ? page.HeaderTop : page.Height - page.Padding.Bottom;
            var height = isHeader ? page.Padding.Top - page.HeaderTop : page.Padding.Bottom - page.FooterBottom;
            // 영역이 좁아도 글이 잘리지 않게 최소 높이를 둔다. 넘치는 글은 본문 쪽으로 겹쳐 그려진다.
            height = Math.Max(height, 40);
            var overlays = new List<FlowBuilder.Overlay>();
            var document = FlowBuilder.BuildArea(area, page, height, number, overlays);
            var paginator = ((IDocumentPaginatorSource)document).DocumentPaginator;
            paginator.PageSize = new Size(page.Width, height);
            using var areaPage = paginator.GetPage(0);
            // 머리말·꼬리말의 띄운 개체도 쪽 전체를 기준으로 자리를 잡는다. 본문보다 아래에 그려진다.
            var placed = Place(overlays, areaPage.Visual, page, top);
            foreach (var (item, at) in placed.Where(p => p.Item.Placement.Wrap == ObjectWrap.BehindText)) FlowBuilder.DrawOverlay(dc, item, at, scale);
            var image = new RenderTargetBitmap(
                Math.Max(1, (int)Math.Round(page.Width * scale)), Math.Max(1, (int)Math.Round(height * scale)),
                96 * scale, 96 * scale, PixelFormats.Pbgra32);
            image.Render(areaPage.Visual);
            image.Freeze();
            dc.DrawImage(image, new Rect(0, top, page.Width, height));
            foreach (var (item, at) in placed.Where(p => p.Item.Placement.Wrap != ObjectWrap.BehindText)) FlowBuilder.DrawOverlay(dc, item, at, scale);
        }
    }

    /// <summary>
    /// 이 쪽에 표시가 놓인 겹쳐 그리는 개체와 그 자리. 표시는 개체가 붙은 문단에 있으므로 표시가 든 쪽에 그린다.
    /// top은 visual을 쪽에 놓은 높이다(머리말·꼬리말 영역).
    /// </summary>
    private static List<(DocFloat Item, Point At)> Place(List<FlowBuilder.Overlay> overlays, Visual visual, PageSetup page, double top)
    {
        var placed = new List<(DocFloat, Point)>();
        foreach (var overlay in overlays)
        {
            if (!overlay.Marker.IsDescendantOf(visual)) continue;
            var anchor = overlay.Marker.TransformToAncestor(visual).Transform(new Point());
            anchor.Y += top;
            placed.Add((overlay.Float, FlowBuilder.Locate(overlay.Float.Placement, anchor, page)));
        }
        return placed;
    }

    private static void DrawPageNumber(DrawingContext dc, DocSection section, int number, double scale)
    {
        if (section.PageNumber is not { Position: not PageNumberPosition.None } setup) return;
        var page = section.Page;
        var text = FlowBuilder.PageNumberText(setup.Text(number), scale);
        var odd = number % 2 == 1;
        var (top, align) = setup.Position switch
        {
            PageNumberPosition.TopLeft => (true, -1),
            PageNumberPosition.TopCenter => (true, 0),
            PageNumberPosition.TopRight => (true, 1),
            PageNumberPosition.BottomLeft => (false, -1),
            PageNumberPosition.BottomRight => (false, 1),
            PageNumberPosition.OutsideTop => (true, odd ? 1 : -1),
            PageNumberPosition.OutsideBottom => (false, odd ? 1 : -1),
            PageNumberPosition.InsideTop => (true, odd ? -1 : 1),
            PageNumberPosition.InsideBottom => (false, odd ? -1 : 1),
            _ => (false, 0),
        };
        var x = align switch
        {
            < 0 => page.Padding.Left,
            > 0 => page.Width - page.Padding.Right - text.Width,
            _ => (page.Width - text.Width) / 2,
        };
        // 머리말·꼬리말 영역 가운데에 놓는다.
        var y = top
            ? (page.HeaderTop + page.Padding.Top) / 2 - text.Height / 2
            : page.Height - (page.Padding.Bottom + page.FooterBottom) / 2 - text.Height / 2;
        dc.DrawText(text, new Point(x, y));
    }

    public void Dispose() => _dispatcher.InvokeShutdown();
}
