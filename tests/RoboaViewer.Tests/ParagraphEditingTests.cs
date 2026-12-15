using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using RoboaViewer.Core;
using RoboaViewer.Plugin.Documents;

namespace RoboaViewer.Tests;

public static class ParagraphEditingTests
{
    private const string WordNs = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string HwpNs = "http://www.hancom.co.kr/hwpml/2011/paragraph";

    private static readonly IParagraphDocumentFormat Word = new DocxEditor();
    private static readonly IParagraphDocumentFormat Hwpx = new HwpxEditor();

    private static string Zip(string extension, params (string Name, string Content, bool Stored)[] entries)
    {
        var path = Path.Combine(Path.GetTempPath(), $"roboa-para-{Guid.NewGuid():N}{extension}");
        using var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create);
        foreach (var (name, content, stored) in entries)
        {
            using var stream = zip.CreateEntry(name, stored ? CompressionLevel.NoCompression : CompressionLevel.Optimal).Open();
            stream.Write(Encoding.UTF8.GetBytes(content));
        }
        return path;
    }

    private static XDocument Part(string path, string name)
    {
        using var zip = ZipFile.OpenRead(path);
        using var stream = zip.GetEntry(name)!.Open();
        return XDocument.Load(stream, LoadOptions.PreserveWhitespace);
    }

    private static string Docx() => Zip(".docx",
        ("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>", false),
        ("word/document.xml",
            $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:document xmlns:w=\"{WordNs}\"><w:body>" +
            "<w:p><w:r><w:rPr><w:b/></w:rPr><w:t>굵은 글 </w:t></w:r><w:r><w:t>보통 글</w:t></w:r></w:p>" +
            "<w:p><w:pPr><w:rPr><w:i/></w:rPr></w:pPr></w:p>" +
            "<w:tbl><w:tr><w:tc><w:p><w:r><w:t>칸 안</w:t></w:r></w:p></w:tc></w:tr></w:tbl>" +
            "<w:p><w:r><w:t>그대로</w:t></w:r></w:p>" +
            "</w:body></w:document>", false),
        ("word/media/image1.png", "그림 자리", false));

    private static string HwpxFile() => Zip(".hwpx",
        ("mimetype", "application/hwp+zip", true),
        ("Contents/header.xml", "<head/>", false),
        ("Contents/section0.xml",
            $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><hs:sec xmlns:hs=\"http://www.hancom.co.kr/hwpml/2011/section\" xmlns:hp=\"{HwpNs}\">" +
            "<hp:p id=\"1\"><hp:run charPrIDRef=\"3\"><hp:t>첫 문단<hp:tab/>탭 뒤</hp:t></hp:run><hp:linesegarray><hp:lineseg textpos=\"0\"/></hp:linesegarray></hp:p>" +
            "<hp:p id=\"2\"><hp:run charPrIDRef=\"5\"/><hp:linesegarray><hp:lineseg textpos=\"0\"/></hp:linesegarray></hp:p>" +
            "<hp:p id=\"3\"><hp:run charPrIDRef=\"0\"><hp:tbl><hp:tr><hp:tc><hp:subList><hp:p id=\"4\"><hp:run charPrIDRef=\"1\"><hp:t>칸 안</hp:t></hp:run></hp:p></hp:subList></hp:tc></hp:tr></hp:tbl><hp:t>표 옆</hp:t></hp:run><hp:linesegarray><hp:lineseg textpos=\"0\"/></hp:linesegarray></hp:p>" +
            "</hs:sec>", false));

    private static void With(string path, Action run)
    {
        try { run(); }
        finally { File.Delete(path); }
    }

    private static void Save(IParagraphDocumentFormat format, string path, Func<string, string> change)
    {
        var document = format.ReadParagraphs(path);
        format.WriteParagraphs(document with { Paragraphs = document.Paragraphs.Select(change).ToList() }, path);
    }

    public static void 워드_문단을_표_안까지_차례대로_읽는다()
    {
        var path = Docx();
        With(path, () => Check.Equal("굵은 글 보통 글||칸 안|그대로", string.Join("|", Word.ReadParagraphs(path).Paragraphs)));
    }

    public static void 워드_글자를_고쳐도_고치지_않은_글자의_서식이_남는다()
    {
        var path = Docx();
        With(path, () =>
        {
            Save(Word, path, text => text.Replace("보통 글", "보통으로 쓴 글").Replace("칸 안", "칸 안쪽"));
            Check.Equal("굵은 글 보통으로 쓴 글||칸 안쪽|그대로", string.Join("|", Word.ReadParagraphs(path).Paragraphs));
            XNamespace w = WordNs;
            var runs = Part(path, "word/document.xml").Descendants(w + "p").First().Elements(w + "r").ToList();
            Check.Equal(2, runs.Count);
            Check.Equal("굵은 글 ", runs[0].Element(w + "t")!.Value);
            Check.Equal(true, runs[0].Element(w + "rPr")?.Element(w + "b") is not null);
            Check.Equal("보통으로 쓴 글", runs[1].Element(w + "t")!.Value);
            using var zip = ZipFile.OpenRead(path);
            Check.Equal("[Content_Types].xml|word/document.xml|word/media/image1.png", string.Join("|", zip.Entries.Select(e => e.FullName)));
            using var image = new StreamReader(zip.GetEntry("word/media/image1.png")!.Open());
            Check.Equal("그림 자리", image.ReadToEnd());
        });
    }

    public static void 워드_빈_문단에_글을_넣으면_문단_끝의_글자_모양을_따른다()
    {
        var path = Docx();
        With(path, () =>
        {
            var document = Word.ReadParagraphs(path);
            Word.WriteParagraphs(document with { Paragraphs = [document.Paragraphs[0], "  새로 쓴 글\r\n둘째 줄", .. document.Paragraphs.Skip(2)] }, path);
            XNamespace w = WordNs;
            var run = Part(path, "word/document.xml").Descendants(w + "p").ElementAt(1).Element(w + "r")!;
            Check.Equal("  새로 쓴 글 둘째 줄", run.Element(w + "t")!.Value);
            Check.Equal("preserve", run.Element(w + "t")!.Attribute(XNamespace.Xml + "space")?.Value);
            Check.Equal(true, run.Element(w + "rPr")?.Element(w + "i") is not null);
        });
    }

    public static void 한글_문단을_고치면_줄_나눔_기록만_지우고_나머지는_둔다()
    {
        var path = HwpxFile();
        With(path, () =>
        {
            Check.Equal("첫 문단탭 뒤||표 옆|칸 안", string.Join("|", Hwpx.ReadParagraphs(path).Paragraphs));
            Save(Hwpx, path, text => text.Replace("첫 문단", "고친 문단").Replace("칸 안", "칸 안쪽"));
            Check.Equal("고친 문단탭 뒤||표 옆|칸 안쪽", string.Join("|", Hwpx.ReadParagraphs(path).Paragraphs));
            XNamespace hp = HwpNs;
            var paragraphs = Part(path, "Contents/section0.xml").Descendants(hp + "p").ToDictionary(p => p.Attribute("id")!.Value);
            Check.Equal(false, paragraphs["1"].Elements(hp + "linesegarray").Any());
            Check.Equal(true, paragraphs["1"].Descendants(hp + "tab").Any());
            Check.Equal("3", paragraphs["1"].Element(hp + "run")!.Attribute("charPrIDRef")!.Value);
            Check.Equal(true, paragraphs["2"].Elements(hp + "linesegarray").Any());
            Check.Equal(true, paragraphs["3"].Elements(hp + "linesegarray").Any());
            using var zip = ZipFile.OpenRead(path);
            Check.Equal("mimetype", zip.Entries[0].FullName);
            Check.Equal(zip.Entries[0].Length, zip.Entries[0].CompressedLength);
            Check.Equal("application/hwp+zip", new StreamReader(zip.Entries[0].Open()).ReadToEnd());
            // XML 선언은 원래 것 그대로이고 앞에 BOM을 붙이지 않는다.
            using var raw = new MemoryStream();
            zip.GetEntry("Contents/section0.xml")!.Open().CopyTo(raw);
            Check.Equal(true, Encoding.UTF8.GetString(raw.ToArray()).StartsWith("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><hs:sec ", StringComparison.Ordinal));
        });
    }

    public static void 한글_빈_문단에_글을_넣는다()
    {
        var path = HwpxFile();
        With(path, () =>
        {
            Save(Hwpx, path, text => text.Length == 0 ? "새로 쓴 글" : text);
            XNamespace hp = HwpNs;
            var empty = Part(path, "Contents/section0.xml").Descendants(hp + "p").Single(p => p.Attribute("id")!.Value == "2");
            Check.Equal("새로 쓴 글", empty.Element(hp + "run")!.Element(hp + "t")!.Value);
            Check.Equal("5", empty.Element(hp + "run")!.Attribute("charPrIDRef")!.Value);
        });
    }

    public static void 고친_것이_없으면_파일을_건드리지_않고_다른_데서_바뀐_파일에는_쓰지_않는다()
    {
        var path = HwpxFile();
        With(path, () =>
        {
            var before = Convert.ToHexString(File.ReadAllBytes(path));
            var opened = Hwpx.ReadParagraphs(path);
            Hwpx.WriteParagraphs(opened, path);
            Check.Equal(before, Convert.ToHexString(File.ReadAllBytes(path)));

            Save(Hwpx, path, text => text.Replace("첫 문단", "남이 고친 문단"));
            var stale = opened with { Paragraphs = opened.Paragraphs.Select(text => text + "!").ToList() };
            var refused = false;
            try { Hwpx.WriteParagraphs(stale, path); }
            catch (InvalidDataException) { refused = true; }
            Check.Equal(true, refused);
            Check.Equal("남이 고친 문단탭 뒤||표 옆|칸 안", string.Join("|", Hwpx.ReadParagraphs(path).Paragraphs));
        });
    }
}
