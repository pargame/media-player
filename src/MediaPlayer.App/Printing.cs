using System.Globalization;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Xps;

namespace MediaPlayer.App;

/// <summary>인쇄할 종이. 크기와 여백의 단위는 1/96인치다.</summary>
internal sealed record PrintPaper(double Width, double Height, double Margin)
{
    public Rect Content => new(Margin, Margin, Math.Max(1, Width - 2 * Margin), Math.Max(1, Height - 2 * Margin));

    public bool IsLandscape => Width > Height;

    public PrintPaper WithMargin(double margin) => this with { Margin = Math.Max(Margin, margin) };

    /// <summary>같은 종이를 가로(또는 세로)로 돌려 놓은 것.</summary>
    public PrintPaper Turned() => this with { Width = Height, Height = Width };

    /// <summary>
    /// 인쇄 창을 띄우기 전, 미리보기에 쓸 종이. 그 프린터(null이면 기본 프린터)의 용지와 방향을 따르고, 알아내지 못하면 A4 세로다.
    /// 프린터에 물어보느라 오래 걸릴 수 있으므로 백그라운드에서 부른다.
    /// </summary>
    public static PrintPaper Of(string? printer)
    {
        try
        {
            using var queue = printer is null ? LocalPrintServer.GetDefaultPrintQueue() : Printers.Find(printer);
            var ticket = queue?.UserPrintTicket ?? queue?.DefaultPrintTicket;
            if (ticket?.PageMediaSize is { Width: { } width, Height: { } height })
            {
                var landscape = ticket.PageOrientation is PageOrientation.Landscape or PageOrientation.ReverseLandscape;
                return landscape ? new PrintPaper(height, width, 0) : new PrintPaper(width, height, 0);
            }
        }
        catch (Exception ex) when (Printers.IsPrintFailure(ex))
        {
        }
        return new PrintPaper(793.7, 1122.5, 0);
    }

    /// <summary>인쇄 창에서 고른 용지와 방향. 여백은 프린터가 찍지 못하는 가장자리 가운데 가장 넓은 쪽으로 잡는다.</summary>
    public static PrintPaper From(PrintDialog dialog)
    {
        double width = dialog.PrintableAreaWidth, height = dialog.PrintableAreaHeight;
        double margin = 0;
        try
        {
            if (dialog.PrintQueue.GetPrintCapabilities(dialog.PrintTicket).PageImageableArea is { } area)
            {
                // 가로 방향일 때 이 값이 어느 변 기준인지는 프린터 드라이버마다 달라서, 네 변 가운데 가장 큰 값을 모든 변에 쓴다.
                double longSide = Math.Max(width, height), shortSide = Math.Min(width, height);
                double extentLong = Math.Max(area.ExtentWidth, area.ExtentHeight), extentShort = Math.Min(area.ExtentWidth, area.ExtentHeight);
                margin = new[]
                {
                    area.OriginWidth, area.OriginHeight,
                    longSide - extentLong - Math.Max(area.OriginWidth, area.OriginHeight),
                    shortSide - extentShort - Math.Min(area.OriginWidth, area.OriginHeight),
                }.Max();
            }
        }
        catch (PrintQueueException)
        {
        }
        return new PrintPaper(width, height, Math.Clamp(margin, 0, Math.Min(width, height) / 4));
    }
}

/// <summary>
/// Windows에 등록된 프린터 하나. 프린터 개체(PrintQueue)는 만든 스레드에서만 쓸 수 있어서, 화면에는 이름 같은 값만 넘긴다.
/// IsVirtual은 종이에 찍지 않고 파일로 저장하거나 다른 프로그램으로 보내는 것(PDF로 인쇄, XPS, 팩스 등)이다.
/// </summary>
internal sealed record PrinterInfo(string FullName, string Name, bool IsVirtual, bool IsDefault)
{
    public bool SavesPdf => IsVirtual && Name.Contains("PDF", StringComparison.OrdinalIgnoreCase);

    public string Label => SavesPdf ? $"PDF로 저장 · {Name}" : Name;
}

internal static class Printers
{
    private static readonly EnumeratedPrintQueueTypes[] Kinds =
        [EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections];

    // 종이에 찍지 않는 프린터가 쓰는 포트와, 드라이버 이름에 들어가는 말.
    private static readonly string[] VirtualPorts = ["PORTPROMPT:", "FILE:", "NUL:", "SHRFAX:", "XPSPORT:"];
    private static readonly string[] VirtualDrivers = ["PDF", "XPS", "OneNote", "Fax"];

    /// <summary>
    /// 등록된 프린터 목록. 종이에 찍는 프린터가 앞에 오고, 그 안에서는 기본 프린터가 먼저다.
    /// 프린터 드라이버에 물어보느라 오래 걸릴 수 있으므로 백그라운드에서 부른다.
    /// </summary>
    public static IReadOnlyList<PrinterInfo> Load()
    {
        var list = new List<PrinterInfo>();
        try
        {
            string? preferred = null;
            try
            {
                using var queue = LocalPrintServer.GetDefaultPrintQueue();
                preferred = queue?.FullName;
            }
            catch (Exception ex) when (IsPrintFailure(ex))
            {
            }
            using var server = new LocalPrintServer();
            foreach (var queue in server.GetPrintQueues(Kinds))
            {
                using (queue)
                {
                    list.Add(new PrinterInfo(queue.FullName, queue.Name,
                        IsVirtual(queue.QueuePort?.Name, queue.QueueDriver?.Name), queue.FullName == preferred));
                }
            }
        }
        catch (Exception ex) when (IsPrintFailure(ex))
        {
        }
        return list.OrderBy(p => p.IsVirtual).ThenByDescending(p => p.IsDefault)
            .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>처음에 골라 둘 프린터. 기본 프린터가 있으면 그것, 없으면 목록의 첫 번째다.</summary>
    public static PrinterInfo? Preferred(IReadOnlyList<PrinterInfo> printers) =>
        printers.FirstOrDefault(p => p.IsDefault) ?? printers.FirstOrDefault();

    /// <summary>이름으로 프린터 개체를 찾는다. 돌려준 개체는 부른 스레드에서만 쓴다.</summary>
    public static PrintQueue? Find(string fullName)
    {
        try
        {
            using var server = new LocalPrintServer();
            PrintQueue? found = null;
            foreach (var queue in server.GetPrintQueues(Kinds))
            {
                if (found is null && queue.FullName == fullName) found = queue;
                else queue.Dispose();
            }
            return found;
        }
        catch (Exception ex) when (IsPrintFailure(ex))
        {
            return null;
        }
    }

    public static bool IsVirtual(string? port, string? driver) =>
        (port is not null && VirtualPorts.Any(p => port.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
        || (driver is not null && VirtualDrivers.Any(d => driver.Contains(d, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Windows의 "프린터 및 스캐너" 설정을 연다. 프린터를 찾아 등록하는 일은 Windows가 한다.</summary>
    public static bool OpenSettings()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:printers") { UseShellExecute = true })?.Dispose();
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    public static bool IsPrintFailure(Exception ex) =>
        ex is PrintSystemException or InvalidOperationException or NullReferenceException;
}

/// <summary>종이 하나에 맞춰 나눈 쪽들. Page는 부를 때마다 그 쪽을 새로 그려서 준다.</summary>
internal sealed record PrintPages(int Count, Func<int, Task<Visual>> Page);

/// <summary>
/// 인쇄할 것 하나. 쪽 나누기는 종이에 따라 달라지므로(표는 종이가 넓으면 열이 더 들어간다), 미리보기와 인쇄가 저마다 종이를 주고
/// 쪽을 받아 간다. 다 쓰면 Dispose해서 따로 열어 둔 문서를 닫는다.
/// </summary>
internal sealed class PrintJob(string name, Func<PrintPaper, PrintPages> layout, IDisposable? resource = null) : IDisposable
{
    public string Name => name;

    public PrintPages Layout(PrintPaper paper) => layout(paper);

    public void Dispose() => resource?.Dispose();
}

internal static class Printing
{
    // 쪽 그림을 그릴 해상도. 글자가 또렷하면서도 인쇄 작업이 너무 커지지 않는 값이다.
    public const double PageDpi = 200;
    // 문서·사진의 여백. 프린터가 찍지 못하는 가장자리가 이보다 넓으면 그쪽을 따른다.
    public const double PictureMargin = 12;
    public const double TableMargin = 48;

    /// <summary>
    /// 쪽을 하나씩 만들어 프린터(또는 XPS 파일)에 넘긴다. 쪽을 한꺼번에 만들어 두지 않으므로 쪽이 많아도 메모리를 한 쪽만큼만 쓴다.
    /// 화면 스레드에서 부르고, 쪽 사이마다 화면이 움직일 틈을 준다. 취소되면 인쇄 작업을 버린다.
    /// </summary>
    public static async Task WriteAsync(XpsDocumentWriter writer, PrintTicket? ticket, int count, Func<int, Task<Visual>> page,
        IProgress<int>? progress, CancellationToken token)
    {
        var collator = (VisualsToXpsDocument)(ticket is null ? writer.CreateVisualsCollator() : writer.CreateVisualsCollator(ticket, ticket));
        collator.BeginBatchWrite();
        try
        {
            for (var i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                collator.Write(await page(i));
                progress?.Report(i + 1);
                await Dispatcher.Yield(DispatcherPriority.Background);
            }
        }
        catch
        {
            try { collator.Cancel(); }
            catch (Exception ex) when (ex is InvalidOperationException or PrintSystemException or XpsWriterException) { }
            throw;
        }
        collator.EndBatchWrite();
    }

    /// <summary>size(1/96인치) 크기의 쪽이나 사진을 종이에 얹을 때의 배율과 돌릴지 여부. 종이보다 크면 줄이고, 작아도 키우지는 않는다.</summary>
    public static (double Scale, bool Rotate) Fit(Size size, PrintPaper paper)
    {
        var area = paper.Content;
        var upright = Math.Min(area.Width / size.Width, area.Height / size.Height);
        var turned = Math.Min(area.Width / size.Height, area.Height / size.Width);
        // 가로로 긴 쪽을 세로 종이에(또는 그 반대로) 찍을 때는 돌려야 크게 들어간다. 돌리지 않아도 제 크기로 들어가면 그대로 둔다.
        var rotate = upright < 1 && turned > upright * 1.01;
        return (Math.Min(1, rotate ? turned : upright), rotate);
    }

    /// <summary>그림 한 장을 종이 가운데에 얹은 쪽. size는 그림을 줄이지 않았을 때의 크기(1/96인치)다.</summary>
    public static Visual PicturePage(BitmapSource image, Size size, PrintPaper paper)
    {
        var (scale, rotate) = Fit(size, paper);
        double width = size.Width * scale, height = size.Height * scale;
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using var dc = visual.RenderOpen();
        dc.PushTransform(new TranslateTransform(paper.Width / 2, paper.Height / 2));
        if (rotate) dc.PushTransform(new RotateTransform(90));
        dc.DrawImage(image, new Rect(-width / 2, -height / 2, width, height));
        return visual;
    }
}

/// <summary>
/// 표 한 장(시트)을 여러 쪽으로 나눈 인쇄 배치. 열 너비는 내용에 맞추고, 종이 너비를 조금 넘으면 줄여서 한 쪽에 넣으며,
/// 그래도 넘으면 열을 묶음으로 나눠 왼쪽 묶음부터 차례로 찍는다. 화면 테마와 상관없이 흰 바탕에 검은 글자로 찍는다.
/// </summary>
internal sealed class TablePrint
{
    private const double FontSize = 12;
    private const double RowHeight = 20;
    private const double CellPadding = 5;
    private const double MinColumnWidth = 36;
    private const double MaxColumnWidth = 260;
    private const double HeaderHeight = 22;
    private const double FooterHeight = 20;
    // 이보다 더 줄여야 하면 글자가 너무 작아지므로 열을 나눠 찍는다.
    private const double MinScale = 0.6;

    private static readonly Typeface Font = new("Malgun Gothic");
    private static readonly Brush Ink = Brushes.Black;
    private static readonly Brush Faint = Frozen(new SolidColorBrush(Color.FromRgb(0x70, 0x70, 0x70)));
    private static readonly Pen Line = FrozenPen(new SolidColorBrush(Color.FromRgb(0xB8, 0xB8, 0xB8)), 0.6);

    private readonly IReadOnlyList<IReadOnlyList<string>> _rows;
    private readonly string _title;
    private readonly PrintPaper _paper;
    private readonly double[] _widths;
    private readonly double _scale;
    private readonly List<(int First, int Count)> _strips = [];
    private readonly int _rowsPerPage;
    private readonly int _rowBlocks;

    public TablePrint(IReadOnlyList<IReadOnlyList<string>> rows, string title, PrintPaper paper)
    {
        _title = title;
        _paper = paper;
        // 뒤쪽의 빈 행과 빈 열은 찍지 않는다.
        var rowCount = rows.Count;
        while (rowCount > 0 && rows[rowCount - 1].All(string.IsNullOrEmpty)) rowCount--;
        _rows = rows.Take(rowCount).ToList();
        var columns = 0;
        foreach (var row in _rows)
            for (var c = row.Count - 1; c >= columns; c--)
                if (!string.IsNullOrEmpty(row[c]))
                {
                    columns = c + 1;
                    break;
                }

        var content = paper.Content;
        _widths = new double[columns];
        for (var c = 0; c < columns; c++)
        {
            // 칸마다 재면 행이 많은 표에서 너무 오래 걸리므로, 열에서 가장 길어 보이는 글자 하나만 잰다.
            var longest = "";
            var weight = 0;
            foreach (var row in _rows)
            {
                if (c >= row.Count) continue;
                var w = Weight(row[c]);
                if (w > weight) (longest, weight) = (row[c], w);
            }
            _widths[c] = Math.Clamp(Text(longest, Ink).WidthIncludingTrailingWhitespace + 2 * CellPadding + 2, MinColumnWidth, MaxColumnWidth);
        }

        var total = _widths.Sum();
        _scale = total <= content.Width ? 1 : Math.Max(MinScale, content.Width / total);
        var available = content.Width / _scale;
        for (var c = 0; c < columns;)
        {
            var first = c;
            double used = 0;
            while (c < columns && (c == first || used + _widths[c] <= available + 0.5))
            {
                _widths[c] = Math.Min(_widths[c], available);
                used += _widths[c];
                c++;
            }
            _strips.Add((first, c - first));
        }

        _rowsPerPage = Math.Max(1, (int)((content.Height - HeaderHeight - FooterHeight) / (RowHeight * _scale)));
        _rowBlocks = (_rows.Count + _rowsPerPage - 1) / _rowsPerPage;
    }

    public int PageCount => _rowBlocks * _strips.Count;

    public Visual Page(int index)
    {
        var (first, count) = _strips[index % _strips.Count];
        var firstRow = index / _strips.Count * _rowsPerPage;
        var rowCount = Math.Min(_rowsPerPage, _rows.Count - firstRow);
        var content = _paper.Content;

        var visual = new DrawingVisual();
        using var dc = visual.RenderOpen();
        var title = Text(_title, Faint, 11, content.Width);
        dc.DrawText(title, new Point(content.Left, content.Top));
        var footer = Text($"{index + 1} / {PageCount}", Faint, 11);
        dc.DrawText(footer, new Point(content.Left + (content.Width - footer.Width) / 2, content.Bottom - footer.Height));

        dc.PushTransform(new TranslateTransform(content.Left, content.Top + HeaderHeight));
        dc.PushTransform(new ScaleTransform(_scale, _scale));
        var width = _widths.Skip(first).Take(count).Sum();
        for (var r = 0; r <= rowCount; r++) dc.DrawLine(Line, new Point(0, r * RowHeight), new Point(width, r * RowHeight));
        double x = 0;
        for (var c = first; c < first + count; c++)
        {
            dc.DrawLine(Line, new Point(x, 0), new Point(x, rowCount * RowHeight));
            for (var r = 0; r < rowCount; r++)
            {
                var row = _rows[firstRow + r];
                if (c >= row.Count || row[c].Length == 0) continue;
                var text = Text(row[c], Ink, FontSize, _widths[c] - 2 * CellPadding);
                var left = TableText.TryParseNumber(row[c], out _) ? x + _widths[c] - CellPadding - text.Width : x + CellPadding;
                dc.DrawText(text, new Point(left, r * RowHeight + (RowHeight - text.Height) / 2));
            }
            x += _widths[c];
        }
        dc.DrawLine(Line, new Point(x, 0), new Point(x, rowCount * RowHeight));
        return visual;
    }

    // 한글처럼 폭이 넓은 글자는 둘로 쳐서, 재지 않고도 가장 길어 보이는 글자를 고른다.
    private static int Weight(string text)
    {
        var weight = 0;
        foreach (var ch in text) weight += ch > 0x2E7F ? 2 : 1;
        return weight;
    }

    private static FormattedText Text(string text, Brush brush, double size = FontSize, double? maxWidth = null)
    {
        // 줄바꿈이 든 칸도 한 줄로 찍는다.
        var line = text.ReplaceLineEndings(" ");
        var formatted = new FormattedText(line, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Font, size, brush, 1.0);
        if (maxWidth is { } width)
        {
            formatted.MaxTextWidth = Math.Max(1, width);
            formatted.MaxLineCount = 1;
            formatted.Trimming = TextTrimming.CharacterEllipsis;
        }
        return formatted;
    }

    private static Brush Frozen(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    private static Pen FrozenPen(Brush brush, double thickness)
    {
        var pen = new Pen(Frozen(brush), thickness);
        pen.Freeze();
        return pen;
    }
}
