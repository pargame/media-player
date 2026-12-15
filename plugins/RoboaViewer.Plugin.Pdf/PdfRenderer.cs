using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using RoboaViewer.Core;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;

namespace RoboaViewer.Plugin.Pdf;

/// <summary>Windows에 들어 있는 PDF 엔진(Windows.Data.Pdf)으로 PDF를 쪽마다 그린다.</summary>
public sealed class PdfRenderer : IDocumentRenderer
{
    public string Name => "Windows PDF 엔진";

    public IReadOnlyCollection<string> Extensions { get; } = [".pdf"];

    public IDocument Open(string path)
    {
        try
        {
            var file = StorageFile.GetFileFromPathAsync(Path.GetFullPath(path)).AsTask().GetAwaiter().GetResult();
            return new Document(PdfDocument.LoadFromFileAsync(file).AsTask().GetAwaiter().GetResult());
        }
        catch (Exception ex) when (ex.HResult == unchecked((int)0x8007052B))
        {
            throw new InvalidOperationException("암호가 걸린 PDF는 열 수 없어요", ex);
        }
    }

    private sealed class Document(PdfDocument pdf) : IDocument
    {
        private readonly object _gate = new();

        public int PageCount => (int)pdf.PageCount;

        public Size GetPageSize(int index)
        {
            lock (_gate)
            {
                using var page = pdf.GetPage((uint)index);
                return new Size(page.Size.Width, page.Size.Height);
            }
        }

        public BitmapSource RenderPage(int index, double scale)
        {
            using var stream = new InMemoryRandomAccessStream();
            lock (_gate)
            {
                using var page = pdf.GetPage((uint)index);
                var options = new PdfPageRenderOptions
                {
                    DestinationWidth = (uint)Math.Max(1, Math.Round(page.Size.Width * scale)),
                    DestinationHeight = (uint)Math.Max(1, Math.Round(page.Size.Height * scale)),
                    BackgroundColor = global::Windows.UI.Color.FromArgb(255, 255, 255, 255),
                };
                page.RenderToStreamAsync(stream, options).AsTask().GetAwaiter().GetResult();
            }
            stream.Seek(0);
            var decoder = BitmapDecoder.Create(stream.AsStream(), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames[0];
            frame.Freeze();
            return frame;
        }

        public void Dispose()
        {
        }
    }
}
