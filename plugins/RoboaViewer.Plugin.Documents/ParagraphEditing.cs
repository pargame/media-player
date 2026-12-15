using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using RoboaViewer.Core;

namespace RoboaViewer.Plugin.Documents;

/// <summary>
/// zip 안의 XML로 된 문서(HWPX, DOCX)에서 문단의 글자만 바꿔 쓰는 공통 부분. 형식마다 다른 것은 어느 XML에서 무엇이 문단이고
/// 무엇이 글자 조각인지뿐이라, 그것만 형식이 정해 준다.
/// </summary>
internal abstract class ParagraphEditing
{
    /// <summary>문단 하나. 글자는 서식이 다른 여러 조각으로 나뉘어 있고, 조각이 하나도 없는 빈 문단도 있다.</summary>
    protected sealed record Paragraph(XElement Element, IReadOnlyList<XObject> Pieces)
    {
        public string Text => string.Concat(Pieces.Select(PieceText));
    }

    /// <summary>글이 든 XML 파일들의 zip 안 이름. 문서에 나오는 차례대로.</summary>
    protected abstract IEnumerable<string> Parts(IReadOnlyList<string> names);

    /// <summary>XML에서 문단들을 문서에 나오는 차례대로 찾는다.</summary>
    protected abstract IEnumerable<Paragraph> Paragraphs(XDocument xml);

    /// <summary>글자 조각이 없는 빈 문단에 글을 넣을 조각을 만들어 붙인다.</summary>
    protected abstract XObject AddPiece(XElement paragraph);

    /// <summary>글자가 바뀐 문단에서 더는 맞지 않는 것(줄 나눔 기록 등)을 걷어 낸다.</summary>
    protected virtual void Changed(XElement paragraph) { }

    private static string PieceText(XObject piece) => piece is XText text ? text.Value : ((XElement)piece).Value;

    private static void SetPieceText(XObject piece, string value)
    {
        if (piece is XText text) text.Value = value;
        else ((XElement)piece).Value = value;
    }

    public ParagraphDocument Read(string path)
    {
        var texts = new List<string>();
        using var zip = new ZipArchive(new MemoryStream(SharedFile.ReadAllBytes(path)), ZipArchiveMode.Read);
        foreach (var part in Parts(zip.Entries.Select(e => e.FullName).ToList()))
            texts.AddRange(Paragraphs(Load(Bytes(zip.GetEntry(part)!))).Select(p => p.Text));
        return new ParagraphDocument(texts, texts.ToArray());
    }

    public void Write(ParagraphDocument document, string path)
    {
        var source = SharedFile.ReadAllBytes(path);
        var replaced = new Dictionary<string, byte[]>();
        using var zip = new ZipArchive(new MemoryStream(source), ZipArchiveMode.Read);
        var original = document.Format as string[];
        var index = 0;
        foreach (var part in Parts(zip.Entries.Select(e => e.FullName).ToList()))
        {
            var bytes = Bytes(zip.GetEntry(part)!);
            var xml = Load(bytes);
            var touched = false;
            foreach (var paragraph in Paragraphs(xml).ToList())
            {
                if (index >= document.Paragraphs.Count || (original is not null && original[index] != paragraph.Text))
                    throw new InvalidDataException("읽은 뒤에 파일이 바뀌었어요. 다시 열어서 고쳐 주세요");
                var text = Clean(document.Paragraphs[index++]);
                if (text == paragraph.Text) continue;
                Apply(paragraph, text);
                touched = true;
            }
            if (touched) replaced[part] = Serialize(xml, bytes);
        }
        if (index != document.Paragraphs.Count) throw new InvalidDataException("읽은 뒤에 파일이 바뀌었어요. 다시 열어서 고쳐 주세요");
        if (replaced.Count == 0) return;

        AtomicFile.Write(path, stream =>
        {
            using var output = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
            // 차례와 저장 방식을 지킨다. HWPX는 맨 앞의 mimetype이 압축 없이 들어 있어야 한다.
            foreach (var entry in zip.Entries)
            {
                var stored = entry.CompressedLength == entry.Length;
                var copy = output.CreateEntry(entry.FullName, stored ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
                copy.LastWriteTime = entry.LastWriteTime;
                using var target = copy.Open();
                if (replaced.TryGetValue(entry.FullName, out var changed)) target.Write(changed);
                else
                {
                    using var from = entry.Open();
                    from.CopyTo(target);
                }
            }
        });
    }

    /// <summary>문단 하나에 들어갈 수 없는 것을 걸러 낸다. 줄바꿈은 빈칸으로 바꾸고, XML에 쓸 수 없는 제어 문자는 뺀다.</summary>
    private static string Clean(string text)
    {
        var clean = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '\r' or '\n') clean.Append(c == '\n' && i > 0 && text[i - 1] == '\r' ? "" : " ");
            else if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) clean.Append(c).Append(text[++i]);
            else if (XmlConvert.IsXmlChar(c)) clean.Append(c);
        }
        return clean.ToString();
    }

    private static byte[] Bytes(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static XDocument Load(byte[] bytes) => XDocument.Load(new MemoryStream(bytes), LoadOptions.PreserveWhitespace);

    /// <summary>
    /// XML을 다시 쓴다. 맨 앞의 선언(과 BOM 유무)은 원래 파일의 것을 그대로 옮겨 적어서, 글자 말고는 달라지는 것이 없게 한다.
    /// </summary>
    private static byte[] Serialize(XDocument xml, byte[] original)
    {
        using var buffer = new MemoryStream();
        var encoding = xml.Declaration?.Encoding;
        var start = original.AsSpan().StartsWith(Encoding.UTF8.GetPreamble()) ? 3 : 0;
        var end = original.AsSpan(start).StartsWith("<?xml"u8) ? original.AsSpan().IndexOf("?>"u8) : -1;
        if (end < 0 || (encoding is not null && !encoding.Equals("utf-8", StringComparison.OrdinalIgnoreCase)))
        {
            xml.Save(buffer, SaveOptions.DisableFormatting);
            return buffer.ToArray();
        }
        buffer.Write(original, 0, end + 2);
        var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), OmitXmlDeclaration = true };
        using (var writer = XmlWriter.Create(buffer, settings)) xml.WriteTo(writer);
        return buffer.ToArray();
    }

    private void Apply(Paragraph paragraph, string text)
    {
        var pieces = paragraph.Pieces.ToList();
        if (pieces.Count == 0) pieces.Add(AddPiece(paragraph.Element));
        var replaced = Splice(pieces.Select(PieceText).ToList(), text);
        for (var i = 0; i < pieces.Count; i++) SetPieceText(pieces[i], replaced[i]);
        Changed(paragraph.Element);
    }

    /// <summary>
    /// 여러 조각으로 나뉜 글을 새 글로 바꾼다. 앞과 뒤에서 그대로인 부분은 원래 조각에 두고 달라진 가운데만 바꿔서,
    /// 고치지 않은 글자의 서식이 남는다. 새로 넣은 글자는 고친 자리 바로 앞 글자가 든 조각에 들어가 그 서식을 따른다.
    /// </summary>
    internal static string[] Splice(IReadOnlyList<string> pieces, string text)
    {
        var old = string.Concat(pieces);
        var head = 0;
        while (head < old.Length && head < text.Length && old[head] == text[head]) head++;
        var tail = 0;
        while (tail < old.Length - head && tail < text.Length - head && old[^(tail + 1)] == text[^(tail + 1)]) tail++;
        var inserted = text[head..(text.Length - tail)];
        var tailStart = old.Length - tail;

        // 넣을 조각: 고친 자리(head) 앞 글자가 든 조각. 맨 앞에서 고쳤으면 글자가 있는 첫 조각.
        var target = -1;
        var start = 0;
        for (var i = 0; i < pieces.Count && target < 0; start += pieces[i].Length, i++)
            if (pieces[i].Length > 0 && start + pieces[i].Length >= Math.Max(head, 1)) target = i;
        if (target < 0) target = pieces.Count - 1;

        var result = new string[pieces.Count];
        start = 0;
        for (var i = 0; i < pieces.Count; i++)
        {
            var end = start + pieces[i].Length;
            var kept = old[start..Math.Clamp(head, start, end)];
            var rest = old[Math.Clamp(tailStart, start, end)..end];
            result[i] = kept + (i == target ? inserted : "") + rest;
            start = end;
        }
        return result;
    }
}

/// <summary>Word 문서(.docx)의 문단 글자를 고친다. 본문(word/document.xml)만 다루고 머리말·꼬리말·각주는 두고 간다.</summary>
public sealed class DocxEditor : IParagraphDocumentFormat
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace Mc = "http://schemas.openxmlformats.org/markup-compatibility/2006";
    private static readonly Editing Engine = new();

    public string Name => "Word 문서 고치기";

    public IReadOnlyCollection<string> Extensions { get; } = [".docx"];

    public ParagraphDocument ReadParagraphs(string path) => Engine.Read(path);

    public void WriteParagraphs(ParagraphDocument document, string path) => Engine.Write(document, path);

    private sealed class Editing : ParagraphEditing
    {
        protected override IEnumerable<string> Parts(IReadOnlyList<string> names) =>
            names.Where(n => n.Equals("word/document.xml", StringComparison.OrdinalIgnoreCase));

        // 글상자는 새 방식(Choice)과 예전 방식(Fallback)으로 두 번 들어 있다. 같은 글이 두 번 나오지 않게 예전 방식 쪽은 건너뛴다.
        protected override IEnumerable<Paragraph> Paragraphs(XDocument xml) =>
            xml.Descendants(W + "p")
                .Where(p => !p.Ancestors(Mc + "Fallback").Any())
                .Select(p => new Paragraph(p, p.Descendants(W + "t").Where(t => t.Ancestors(W + "p").First() == p).ToList<XObject>()));

        protected override XObject AddPiece(XElement paragraph)
        {
            var text = new XElement(W + "t");
            var run = new XElement(W + "r", text);
            // 빈 문단은 문단 끝 표시에 글자 모양을 적어 둔다. 새로 넣는 글자가 그 모양을 따르게 한다.
            if (paragraph.Element(W + "pPr")?.Element(W + "rPr") is { } mark) run.AddFirst(new XElement(W + "rPr", mark.Elements()));
            paragraph.Add(run);
            return text;
        }

        protected override void Changed(XElement paragraph)
        {
            // 앞뒤 빈칸이 지워지지 않게 한다.
            foreach (var text in paragraph.Descendants(W + "t").Where(t => t.Ancestors(W + "p").First() == paragraph))
                text.SetAttributeValue(XNamespace.Xml + "space", "preserve");
        }
    }
}

/// <summary>한글 문서(.hwpx)의 문단 글자를 고친다. 예전 형식(.hwp)은 다루지 않는다.</summary>
public sealed class HwpxEditor : IParagraphDocumentFormat
{
    private static readonly Editing Engine = new();

    public string Name => "한글 문서 고치기";

    public IReadOnlyCollection<string> Extensions { get; } = [".hwpx"];

    public ParagraphDocument ReadParagraphs(string path) => Engine.Read(path);

    public void WriteParagraphs(ParagraphDocument document, string path) => Engine.Write(document, path);

    private sealed class Editing : ParagraphEditing
    {
        private const string Section = "Contents/section";

        protected override IEnumerable<string> Parts(IReadOnlyList<string> names) =>
            names.Where(n => n.StartsWith(Section, StringComparison.OrdinalIgnoreCase) && n.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                .OrderBy(n => int.TryParse(Path.GetFileNameWithoutExtension(n)["section".Length..], out var i) ? i : 0);

        private static bool Is(XElement element, string name) =>
            element.Name.LocalName == name && element.Name.NamespaceName.EndsWith("/paragraph", StringComparison.Ordinal);

        // 글자는 <t> 안에 탭·줄바꿈 같은 표시와 섞여 있어서, <t> 바로 아래의 글자 마디 하나하나가 조각이다.
        protected override IEnumerable<Paragraph> Paragraphs(XDocument xml) =>
            xml.Descendants().Where(e => Is(e, "p")).Select(p => new Paragraph(p,
                p.Descendants().Where(t => Is(t, "t") && t.Ancestors().First(a => Is(a, "p")) == p)
                    .SelectMany(t => t.Nodes().OfType<XText>()).ToList<XObject>()));

        protected override XObject AddPiece(XElement paragraph)
        {
            var space = paragraph.Name.Namespace;
            var text = new XText("");
            // 빈 문단에도 글자 모양을 가리키는 <run>은 있다. 거기에 <t>를 넣는다.
            var run = paragraph.Elements().LastOrDefault(e => Is(e, "run"));
            if (run is null)
            {
                run = new XElement(space + "run", new XAttribute("charPrIDRef", "0"));
                var lines = paragraph.Elements().FirstOrDefault(e => Is(e, "linesegarray"));
                if (lines is not null) lines.AddBeforeSelf(run);
                else paragraph.Add(run);
            }
            var existing = run.Elements().FirstOrDefault(e => Is(e, "t"));
            if (existing is not null) existing.Add(text);
            else run.Add(new XElement(space + "t", text));
            return text;
        }

        // 줄을 어디서 나눴는지 적어 둔 기록은 글자가 바뀌면 맞지 않는다. 지우면 한글이 열 때 다시 계산한다.
        protected override void Changed(XElement paragraph)
        {
            foreach (var lines in paragraph.Elements().Where(e => Is(e, "linesegarray")).ToList()) lines.Remove();
        }
    }
}
