using System.Globalization;
using System.IO;
using System.Text;

namespace RoboaEditor.App;

/// <summary>
/// JPEG 그림을 한 쪽에 한 장씩 담은 PDF를 쓴다. 쪽 크기는 그림을 96dpi로 본 크기라서
/// 화면에서 보던 크기 그대로 열린다.
/// </summary>
internal sealed class PdfWriter : IDisposable
{
    private readonly Stream _stream;
    private readonly List<long> _offsets = [0];
    private readonly List<int> _pageIds = [];

    // 1: 카탈로그, 2: 쪽 목록. 나머지는 쪽을 더할 때마다 이어서 붙인다.
    private const int CatalogId = 1;
    private const int PagesId = 2;

    public PdfWriter(string path)
    {
        _stream = File.Create(path);
        Write("%PDF-1.4\n%âãÏÓ\n");
        _offsets.Add(0);
        _offsets.Add(0);
    }

    /// <param name="pageSize">쪽 크기(DIP). 주지 않으면 그림을 96dpi로 본 크기를 쓴다.</param>
    public void AddJpegPage(byte[] jpeg, int pixelWidth, int pixelHeight, System.Windows.Size? pageSize = null)
    {
        var width = (pageSize?.Width ?? pixelWidth) * 72.0 / 96;
        var height = (pageSize?.Height ?? pixelHeight) * 72.0 / 96;
        var imageId = _offsets.Count;
        var contentId = imageId + 1;
        var pageId = imageId + 2;

        BeginObject(imageId);
        Write($"<< /Type /XObject /Subtype /Image /Width {pixelWidth} /Height {pixelHeight} " +
              $"/ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpeg.Length} >>\nstream\n");
        _stream.Write(jpeg);
        Write("\nendstream\nendobj\n");

        var content = $"q {Num(width)} 0 0 {Num(height)} 0 0 cm /Im0 Do Q";
        BeginObject(contentId);
        Write($"<< /Length {Encoding.ASCII.GetByteCount(content)} >>\nstream\n{content}\nendstream\nendobj\n");

        BeginObject(pageId);
        Write($"<< /Type /Page /Parent {PagesId} 0 R /MediaBox [0 0 {Num(width)} {Num(height)}] " +
              $"/Resources << /XObject << /Im0 {imageId} 0 R >> >> /Contents {contentId} 0 R >>\nendobj\n");
        _pageIds.Add(pageId);
    }

    public void Dispose()
    {
        try
        {
            if (_pageIds.Count == 0) throw new InvalidOperationException("PDF에 넣을 쪽이 없어요");

            BeginObject(PagesId, append: false);
            Write($"<< /Type /Pages /Count {_pageIds.Count} /Kids [{string.Join(" ", _pageIds.Select(id => $"{id} 0 R"))}] >>\nendobj\n");
            BeginObject(CatalogId, append: false);
            Write($"<< /Type /Catalog /Pages {PagesId} 0 R >>\nendobj\n");

            var xref = _stream.Position;
            var table = new StringBuilder($"xref\n0 {_offsets.Count}\n0000000000 65535 f \n");
            foreach (var offset in _offsets.Skip(1)) table.Append($"{offset:D10} 00000 n \n");
            Write(table.ToString());
            Write($"trailer\n<< /Size {_offsets.Count} /Root {CatalogId} 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        }
        finally
        {
            _stream.Dispose();
        }
    }

    private void BeginObject(int id, bool append = true)
    {
        if (append) _offsets.Add(_stream.Position);
        else _offsets[id] = _stream.Position;
        Write($"{id} 0 obj\n");
    }

    private void Write(string text) => _stream.Write(Encoding.Latin1.GetBytes(text));

    private static string Num(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
