using System.IO;
using System.Printing;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Xps.Packaging;
using MediaPlayer.App;

namespace MediaPlayer.Tests;

public static class PrintingTests
{
    // A4 세로, 1/96인치 단위.
    private static readonly PrintPaper A4 = new(793.7, 1122.5, 0);

    public static void 표는_행이_넘치면_다음_쪽으로_넘긴다()
    {
        var rows = Enumerable.Range(1, 100).Select(r => (IReadOnlyList<string>)[$"품목 {r}", $"{r * 1000:N0}", "비고"]).ToList();
        Check.Equal(3, new TablePrint(rows, "표", A4.WithMargin(Printing.TableMargin)).PageCount);
        // 뒤쪽의 빈 행은 찍지 않는다.
        rows.AddRange(Enumerable.Repeat((IReadOnlyList<string>)["", "", ""], 200));
        Check.Equal(3, new TablePrint(rows, "표", A4.WithMargin(Printing.TableMargin)).PageCount);
        Check.Equal(0, new TablePrint([["", ""]], "표", A4).PageCount);
    }

    public static void 표가_종이보다_넓으면_줄이고_그래도_넘으면_열을_나눠_찍는다()
    {
        var paper = A4.WithMargin(Printing.TableMargin);
        // 조금 넘는 표는 줄여서 한 쪽에 넣는다.
        var narrow = Enumerable.Range(0, 10).Select(_ => (IReadOnlyList<string>)Enumerable.Repeat("열두 글자쯤 되는 내용", 6).ToList()).ToList();
        Check.Equal(1, new TablePrint(narrow, "표", paper).PageCount);
        // 많이 넘는 표는 열을 묶음으로 나눈다. 가장 넓은 열(260)이 40개이고 60%까지 줄이면 한 쪽에 4열, 82행이 들어간다.
        var text = new string('가', 80);
        var wide = Enumerable.Range(0, 100).Select(_ => (IReadOnlyList<string>)Enumerable.Repeat(text, 40).ToList()).ToList();
        Check.Equal(20, new TablePrint(wide, "표", paper).PageCount);
    }

    public static void 쪽과_사진은_종이보다_크면_줄이고_방향이_다르면_돌린다()
    {
        var paper = A4.WithMargin(Printing.PictureMargin);
        var landscape = Printing.Fit(new Size(1122.5, 793.7), paper);
        Check.True(landscape.Rotate);
        Check.True(landscape.Scale is > 0.96 and < 0.98);
        Check.Equal((1.0, false), Printing.Fit(new Size(300, 200), paper));
        var tall = Printing.Fit(new Size(2000, 3000), paper);
        Check.True(!tall.Rotate && tall.Scale < 0.4);
    }

    public static void 미리보기는_기본_프린터의_종이를_백그라운드에서_알아낸다()
    {
        // 앱이 부르는 방식 그대로 UI 스레드가 아닌 곳에서 부른다. 프린터가 없는 PC에서는 A4로 돌아온다.
        var paper = Task.Run(() => PrintPaper.Of(null)).GetAwaiter().GetResult();
        Console.WriteLine($"      기본 종이: {paper.Width:0} × {paper.Height:0}");
        Check.True(paper.Width > 200 && paper.Height > 200);
        var turned = paper.Turned();
        Check.Equal(paper.Height, turned.Width);
        Check.Equal(!paper.IsLandscape, turned.IsLandscape);
    }

    public static void PDF로_저장하는_프린터와_종이에_찍는_프린터를_가린다()
    {
        Check.True(Printers.IsVirtual("PORTPROMPT:", "Microsoft Print To PDF"));
        Check.True(Printers.IsVirtual("XPSPort:", "Microsoft XPS Document Writer v4"));
        Check.True(Printers.IsVirtual("SHRFAX:", "Microsoft Shared Fax Driver"));
        Check.True(!Printers.IsVirtual("WSD-754632bf", "Microsoft IPP Class Driver"));
        Check.True(!Printers.IsVirtual("USB001", "Canon G3070 series"));
        Check.True(!Printers.IsVirtual(null, null));

        var pdf = new PrinterInfo("Microsoft Print to PDF", "Microsoft Print to PDF", true, true);
        var real = new PrinterInfo("Canon", "Canon", false, false);
        Check.True(pdf.SavesPdf && !real.SavesPdf);
        Check.Equal(pdf, Printers.Preferred([real, pdf]));
        Check.Equal(real, Printers.Preferred([real]));
        Check.True(Printers.Preferred([]) is null);

        // 이 PC에 등록된 프린터를 앱이 부르는 방식대로 백그라운드에서 읽는다. 종이에 찍는 프린터가 앞에 온다.
        var found = Task.Run(Printers.Load).GetAwaiter().GetResult();
        foreach (var printer in found) Console.WriteLine($"      {(printer.IsVirtual ? "파일" : "종이")} {(printer.IsDefault ? "기본" : "    ")} {printer.Label}");
        Check.True(found.SkipWhile(p => !p.IsVirtual).All(p => p.IsVirtual));
        Check.True(found.Count(p => p.IsDefault) <= 1);
    }

    public static void 쪽을_차례로_만들어_XPS로_쓴다()
    {
        var folder = Directory.CreateTempSubdirectory("print-test-").FullName;
        try
        {
            var path = Path.Combine(folder, "out.xps");
            var paper = A4.WithMargin(Printing.TableMargin);
            var rows = Enumerable.Range(1, 100).Select(r => (IReadOnlyList<string>)[$"품목 {r}", $"{r * 1000:N0}", "비고"]).ToList();
            var table = new TablePrint(rows, "매출.xlsx · 1월", paper);
            var pages = 0;
            var written = 0;
            OnStaThread(async () =>
            {
                var picture = BitmapSource.Create(400, 200, 96, 96, PixelFormats.Bgr24, null, new byte[400 * 200 * 3], 400 * 3);
                picture.Freeze();
                using (var xps = new XpsDocument(path, FileAccess.ReadWrite))
                {
                    var ticket = new PrintTicket { PageMediaSize = new PageMediaSize(PageMediaSizeName.ISOA4, A4.Width, A4.Height) };
                    await Printing.WriteAsync(XpsDocument.CreateXpsDocumentWriter(xps), ticket, table.PageCount + 1,
                        i => Task.FromResult(i < table.PageCount ? table.Page(i) : Printing.PicturePage(picture, new Size(400, 200), paper)),
                        new Progress<int>(done => written = Math.Max(written, done)), CancellationToken.None);
                }
                using var read = new XpsDocument(path, FileAccess.Read);
                pages = read.GetFixedDocumentSequence().DocumentPaginator.PageCount;
            });
            Check.Equal(4, pages);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    /// <summary>WPF 인쇄는 메시지를 도는 STA 스레드에서만 되므로, 그런 스레드를 만들어 끝까지 돌린다.</summary>
    private static void OnStaThread(Func<Task> work)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            var frame = new DispatcherFrame();
            _ = Run();
            Dispatcher.PushFrame(frame);
            Dispatcher.CurrentDispatcher.InvokeShutdown();

            async Task Run()
            {
                try { await work(); }
                catch (Exception ex) { error = ex; }
                finally { frame.Continue = false; }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw new InvalidOperationException(error.ToString());
    }
}
