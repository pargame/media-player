using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RoboaEditor.App;
using RoboaEditor.Core;

namespace RoboaEditor.Tests;

public static class PrintingTests
{
    // A4 세로, 1/96인치 단위.
    private static readonly PrintPaper A4 = new(793.7, 1122.5, 0);

    public static void 프린터_답을_기다리지_않고_인쇄해도_진짜_종이에_맞춘다()
    {
        var wide = new PrintPaper(1000, 1400, 20);
        var request = new PrintRequest("p", PrintPaper.A4.Turned(), 2, true, [0, 1, 2], All: true);
        var fitted = request.On(new PrinterSetup(wide, false), _ => 2);
        Check.Equal(wide.Turned(), fitted.Paper);
        Check.True(!fitted.Color, "흑백 프린터");
        Check.Equal("0,1", string.Join(",", fitted.Pages));
        // 고른 쪽만 찍을 때는 종이가 바뀌어 없어진 쪽만 빼고, 종이가 같으면 그대로 둔다.
        Check.Equal("1", string.Join(",", (request with { All = false, Pages = [1, 2] }).On(new PrinterSetup(wide, true), _ => 2).Pages));
        Check.Equal("0,1,2", string.Join(",", request.On(new PrinterSetup(PrintPaper.A4, true), _ => throw new InvalidOperationException("다시 나누면 안 됨")).Pages));
    }

    public static void 표는_행이_넘치면_다음_쪽으로_넘긴다()
    {
        var rows = Enumerable.Range(1, 100).Select(r => (IReadOnlyList<string>)[$"품목 {r}", $"{r * 1000:N0}", "비고"]).ToList();
        Check.Equal(3, new TablePrint(new(rows), "표", A4.WithMargin(Printing.TableMargin)).PageCount);
        // 뒤쪽의 빈 행은 찍지 않는다.
        rows.AddRange(Enumerable.Repeat((IReadOnlyList<string>)["", "", ""], 200));
        Check.Equal(3, new TablePrint(new(rows), "표", A4.WithMargin(Printing.TableMargin)).PageCount);
        Check.Equal(0, new TablePrint(new([["", ""]]), "표", A4).PageCount);
    }

    public static void 표가_종이보다_넓으면_줄이고_그래도_넘으면_열을_나눠_찍는다()
    {
        var paper = A4.WithMargin(Printing.TableMargin);
        // 조금 넘는 표는 줄여서 한 쪽에 넣는다.
        var narrow = Enumerable.Range(0, 10).Select(_ => (IReadOnlyList<string>)Enumerable.Repeat("열두 글자쯤 되는 내용", 6).ToList()).ToList();
        Check.Equal(1, new TablePrint(new(narrow), "표", paper).PageCount);
        // 많이 넘는 표는 열을 묶음으로 나눈다. 가장 넓은 열(260)이 40개이고 60%까지 줄이면 한 쪽에 4열, 82행이 들어간다.
        var text = new string('가', 80);
        var wide = Enumerable.Range(0, 100).Select(_ => (IReadOnlyList<string>)Enumerable.Repeat(text, 40).ToList()).ToList();
        Check.Equal(20, new TablePrint(new(wide), "표", paper).PageCount);
    }

    public static void 표의_서식과_병합과_너비가_종이에도_나온다()
    {
        var paper = A4.WithMargin(Printing.TableMargin);
        var plain = CellStyle.Default;
        var red = plain with { Fill = "#FF0000" };
        // 첫 줄의 두 칸을 합쳐 빨갛게 칠했고, 아래 줄은 비어 있지만 오른쪽 칸에 테두리가 있다.
        var table = new TablePrint(new([["제목", ""], ["", ""]], [[red, red], [plain, plain with { Bottom = new CellEdge(CellLine.Thick) }]],
            [new CellRange(0, 0, 1, 2)], [100, 200], [40, 30]), "표", paper);
        Check.Equal(1, table.PageCount);
        OnStaThread(() =>
        {
            var page = new FormatConvertedBitmap(Printing.Raster(table.Page(0), paper), PixelFormats.Bgra32, null, 0);
            (byte R, byte G, byte B) At(double x, double y)
            {
                var pixel = new byte[4];
                var scale = page.PixelWidth / paper.Width;
                page.CopyPixels(new Int32Rect((int)((paper.Content.Left + x) * scale), (int)((paper.Content.Top + 22 + y) * scale), 1, 1), pixel, 4, 0);
                // 빈 곳은 투명하고, 프린터로 넘길 때 흰 바탕에 얹는다.
                byte OnWhite(byte channel) => (byte)(channel * pixel[3] / 255 + 255 - pixel[3]);
                return (OnWhite(pixel[2]), OnWhite(pixel[1]), OnWhite(pixel[0]));
            }
            Check.Equal(((byte)255, (byte)0, (byte)0), At(8, 6));
            // 두 칸 사이의 선은 병합해서 없어졌다.
            Check.Equal(((byte)255, (byte)0, (byte)0), At(100, 6));
            Check.Equal(((byte)255, (byte)0, (byte)0), At(290, 34));
            Check.Equal(((byte)255, (byte)255, (byte)255), At(200, 55));
            Check.True(At(200, 70) is { R: < 90 }, "굵은 아래 테두리");
            return Task.CompletedTask;
        });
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

    public static void 쪽_범위는_쉼표와_줄표로_적는다()
    {
        Check.Equal("0,1,2,4", string.Join(",", Printing.ParsePages("1-3, 5", 5)!));
        Check.Equal("2,0", string.Join(",", Printing.ParsePages("3,1", 5)!));
        Check.Equal("1,2", string.Join(",", Printing.ParsePages(" 2~3 ", 5)!));
        Check.True(Printing.ParsePages("", 5) is null);
        Check.True(Printing.ParsePages("0", 5) is null);
        Check.True(Printing.ParsePages("4-6", 5) is null);
        Check.True(Printing.ParsePages("3-1", 5) is null);
        Check.True(Printing.ParsePages("1-2-3", 5) is null);
        Check.True(Printing.ParsePages("둘", 5) is null);
    }

    public static void 고른_쪽만_차례로_그려서_프린터에_넘긴다()
    {
        // 종이를 쓰지 않도록 PDF로 저장하는 프린터에 파일 이름을 주고 보낸다. 그런 프린터가 없는 PC에서는 건너뛴다.
        var printer = Task.Run(Printers.Load).GetAwaiter().GetResult().FirstOrDefault(p => p.SavesPdf);
        if (printer is null)
        {
            Console.WriteLine("      PDF로 저장하는 프린터가 없어서 건너뛰어요");
            return;
        }
        var folder = Directory.CreateTempSubdirectory("print-test-").FullName;
        try
        {
            var path = Path.Combine(folder, "out.pdf");
            var paper = Task.Run(() => PrintPaper.Of(printer.FullName)).GetAwaiter().GetResult();
            var rows = Enumerable.Range(1, 100).Select(r => (IReadOnlyList<string>)[$"품목 {r}", $"{r * 1000:N0}", "비고"]).ToList();
            var table = new TablePrint(new(rows), "매출.xlsx · 1월", paper.WithMargin(Printing.TableMargin));
            Check.Equal(3, table.PageCount);
            var drawn = new List<int>();
            var reported = 0;
            OnStaThread(async () =>
            {
                var size = Printing.Raster(table.Page(0), paper);
                Check.Equal((int)Math.Round(paper.Width / 96 * Printing.PageDpi), size.PixelWidth);
                var request = new PrintRequest(printer.FullName, paper, 1, false, [2, 0]);
                await Printing.PrintAsync(request, "점검", index =>
                {
                    drawn.Add(index);
                    return Task.FromResult(table.Page(index));
                }, new Progress<int>(done => reported = Math.Max(reported, done)), CancellationToken.None, path);
            });
            Check.Equal("2,0", string.Join(",", drawn));
            var pdf = File.ReadAllBytes(path);
            Console.WriteLine($"      {printer.Name} → {pdf.Length / 1024:N0} KB");
            Check.True(pdf.Length > 1000 && pdf[0] == '%' && pdf[1] == 'P' && pdf[2] == 'D' && pdf[3] == 'F');
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    public static void 인쇄를_멈추면_남은_쪽을_그리지_않는다()
    {
        var printer = Task.Run(Printers.Load).GetAwaiter().GetResult().FirstOrDefault(p => p.SavesPdf);
        if (printer is null) return;
        var folder = Directory.CreateTempSubdirectory("print-test-").FullName;
        try
        {
            var paper = A4;
            var drawn = 0;
            var cancelled = false;
            using var stop = new CancellationTokenSource();
            OnStaThread(async () =>
            {
                var request = new PrintRequest(printer.FullName, paper, 1, true, [0, 1, 2, 3]);
                try
                {
                    await Printing.PrintAsync(request, "점검", _ =>
                    {
                        drawn++;
                        stop.Cancel();
                        return Task.FromResult<Visual>(new DrawingVisual());
                    }, null, stop.Token, Path.Combine(folder, "out.pdf"));
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                }
            });
            Check.Equal(1, drawn);
            Check.True(cancelled);
        }
        finally
        {
            DeleteFolder(folder);
        }
    }

    public static void 인쇄_현황은_상태를_풀어_말하고_걸려_있는_인쇄를_보여_주고_취소한다()
    {
        Check.Equal(("대기 중", false), PrintQueues.Describe(System.Printing.PrintJobStatus.None));
        Check.Equal(("인쇄 중", false), PrintQueues.Describe(System.Printing.PrintJobStatus.Printing | System.Printing.PrintJobStatus.Spooling));
        // 사람이 손써야 하는 상태가 겹치면 그것을 먼저 알린다.
        Check.Equal(("프린터가 꺼져 있거나 연결이 끊겼어요", true), PrintQueues.Describe(System.Printing.PrintJobStatus.Printing | System.Printing.PrintJobStatus.Offline));
        Check.Equal(("취소하는 중", false), PrintQueues.Describe(System.Printing.PrintJobStatus.Deleting | System.Printing.PrintJobStatus.Error));
        Check.Equal(((string?)null, false), PrintQueues.Describe(System.Printing.PrintQueueStatus.None));
        Check.Equal(((string?)"꺼져 있거나 연결이 끊겼어요", true), PrintQueues.Describe(System.Printing.PrintQueueStatus.Offline | System.Printing.PrintQueueStatus.Printing));
        Check.Equal(((string?)"인쇄 중", false), PrintQueues.Describe(System.Printing.PrintQueueStatus.Printing));

        var today = DateTime.Today.AddHours(9).AddMinutes(5);
        var mine = new QueuedPrint("프린터", 7, "보고서.hwp", "인쇄 중", false, 5, 2, today, Environment.UserName);
        Check.Equal($"  ·  2 / 5쪽  ·  {today:t}", PrintStatusWindow.Detail(mine));
        Check.Equal($"  ·  {today:t}  ·  다른 사람", PrintStatusWindow.Detail(mine with { Pages = 0, Printed = 0, Owner = "다른 사람" }));

        // 종이에 찍는 프린터는 걸린 인쇄가 없어도 나오고, 파일로 저장하는 프린터는 걸린 인쇄가 있을 때만 나온다.
        var idle = Task.Run(PrintQueues.Load).GetAwaiter().GetResult();
        foreach (var queue in idle) Console.WriteLine($"      {queue.Printer.Label} · {queue.State ?? "준비됨"} · 걸린 인쇄 {queue.Prints.Count}개");
        Check.True(idle.All(q => !q.Printer.IsVirtual || q.Prints.Count > 0));

        var printer = Task.Run(Printers.Load).GetAwaiter().GetResult().FirstOrDefault(p => p.SavesPdf);
        if (printer is null)
        {
            Console.WriteLine("      PDF로 저장하는 프린터가 없어서 걸려 있는 인쇄는 건너뛰어요");
            return;
        }
        // 쪽을 그리는 동안에는 인쇄가 프린터에 걸려 있다. 그때 현황에 보이는지 보고 취소한다.
        var folder = Directory.CreateTempSubdirectory("print-test-").FullName;
        try
        {
            var name = $"현황 점검 {Guid.NewGuid():N}";
            QueuedPrint? seen = null;
            QueuedPrint? after = null;
            var cancelled = false;
            OnStaThread(async () =>
            {
                var request = new PrintRequest(printer.FullName, A4, 1, true, [0, 1]);
                try
                {
                    await Printing.PrintAsync(request, name, async index =>
                    {
                        if (index == 0)
                        {
                            seen = Find(await Task.Run(PrintQueues.Load));
                            if (seen is not null) cancelled = await Task.Run(() => PrintQueues.Cancel(seen.Printer, seen.Id));
                            after = Find(await Task.Run(PrintQueues.Load));
                        }
                        return new DrawingVisual();
                    }, null, CancellationToken.None, Path.Combine(folder, "out.pdf"));
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // 취소한 인쇄에 남은 쪽을 보내다가 나는 오류.
                }
            });
            Console.WriteLine($"      걸려 있을 때: {seen?.State ?? "안 보임"} · 취소한 뒤: {after?.State ?? "사라짐"}");
            Check.True(seen is { Printer: var on } && on == printer.FullName);
            Check.True(cancelled);
            Check.True(after is null or { Cancelling: true, State: "취소하는 중" });
            Check.True(Find(Task.Run(PrintQueues.Load).GetAwaiter().GetResult()) is null or { Cancelling: true });

            QueuedPrint? Find(IReadOnlyList<PrinterQueue> queues) => queues.SelectMany(q => q.Prints).FirstOrDefault(p => p.Name == name);
        }
        finally
        {
            DeleteFolder(folder);
        }
    }

    // 인쇄를 멈추거나 취소한 직후에는 Windows 스풀러가 나오던 파일을 잠깐 더 쥐고 있다.
    private static void DeleteFolder(string folder)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Delete(folder, true);
                return;
            }
            catch (IOException) when (attempt < 20)
            {
                Thread.Sleep(100);
            }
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
