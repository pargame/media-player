using RoboaEditor.Core;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Xml.Linq;

namespace RoboaEditor.Plugin.Documents;

/// <summary>
/// HWPX(OWPML, XML을 묶은 zip) 문서를 공통 모델로 읽는다. 이름공간은 판마다 달라서 요소의 로컬 이름만 본다.
/// 읽는 범위는 HWP 리더와 같다.
/// </summary>
internal sealed class HwpxReader
{
    private readonly ZipArchive _zip;
    private readonly Dictionary<string, List<string>> _faces = [];
    private readonly Dictionary<string, CharStyle> _charStyles = [];
    private readonly Dictionary<string, ParaStyle> _paraStyles = [];
    private readonly Dictionary<string, BorderFill> _borderFills = [];
    private readonly Dictionary<string, string> _binItems = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, NumberingDef> _numberings = [];
    private readonly Dictionary<string, string> _bullets = [];
    private readonly Numberer _numberer = new();
    private readonly List<DocBlock> _endnotes = [];
    private DocSection _section = new(PageSetup.Default);
    private NumberingDef? _outline;
    private int _footnoteCount;
    private int _endnoteCount;
    private int? _noteNumber;

    private HwpxReader(ZipArchive zip) => _zip = zip;

    public static List<DocSection> Read(string path)
    {
        using var zip = new ZipArchive(SharedFile.OpenRead(path), ZipArchiveMode.Read);
        var reader = new HwpxReader(zip);
        reader.ReadManifest();
        reader.ReadHeader();
        return reader.ReadSections();
    }

    private XDocument? Load(string name)
    {
        var entry = _zip.GetEntry(name);
        if (entry is null) return null;
        using var stream = entry.Open();
        return XDocument.Load(stream);
    }

    private void ReadManifest()
    {
        var hpf = _zip.Entries.FirstOrDefault(e => e.FullName.EndsWith(".hpf", StringComparison.OrdinalIgnoreCase));
        if (hpf is null) return;
        using var stream = hpf.Open();
        foreach (var item in XDocument.Load(stream).Descendants().Where(e => e.Name.LocalName == "item"))
            if (Attr(item, "id") is { } id && Attr(item, "href") is { } href) _binItems[id] = href;
    }

    private void ReadHeader()
    {
        if (Load("Contents/header.xml") is not { } header) return;
        foreach (var fontface in Elements(header.Root!, "fontface"))
        {
            var fonts = Elements(fontface, "font").OrderBy(f => Int(f, "id")).Select(f => Attr(f, "face") ?? "").ToList();
            _faces[Attr(fontface, "lang") ?? ""] = fonts;
        }
        foreach (var fill in Elements(header.Root!, "borderFill"))
            _borderFills[Attr(fill, "id") ?? ""] = ReadBorderFill(fill) with { Image = ReadBinary(fill.Descendants().FirstOrDefault(d => d.Name.LocalName == "imgBrush")) };
        foreach (var charPr in Elements(header.Root!, "charPr"))
            _charStyles[Attr(charPr, "id") ?? ""] = ReadCharPr(charPr);
        foreach (var paraPr in Elements(header.Root!, "paraPr"))
            _paraStyles[Attr(paraPr, "id") ?? ""] = ReadParaPr(paraPr);
        foreach (var numbering in Elements(header.Root!, "numbering"))
            _numberings[Attr(numbering, "id") ?? ""] = ReadNumbering(numbering);
        foreach (var bullet in Elements(header.Root!, "bullet"))
            _bullets[Attr(bullet, "id") ?? ""] = Numberer.Bullet(Attr(bullet, "char") is { Length: > 0 } c ? c[0] : '\0');
    }

    /// <summary>paraHead의 level은 1부터 센다. 글자 내용이 "^1." 같은 형식 문자열이다.</summary>
    private static NumberingDef ReadNumbering(XElement e)
    {
        var formats = Enumerable.Range(1, 7).Select(i => $"^{i}.").ToArray();
        var shapes = new int[7];
        var starts = Enumerable.Repeat(1, 7).ToArray();
        foreach (var head in e.Elements().Where(x => x.Name.LocalName == "paraHead"))
        {
            var level = Int(head, "level") - 1;
            if (level is < 0 or >= 7) continue;
            formats[level] = head.Value;
            shapes[level] = Numberer.ShapeFromName(Attr(head, "numFormat"));
            starts[level] = Math.Max(1, Int(head, "start", 1));
        }
        return new NumberingDef(formats, shapes, starts);
    }

    private CharStyle ReadCharPr(XElement e)
    {
        var fontRef = Child(e, "fontRef");
        string Face(string lang, string attr) =>
            _faces.TryGetValue(lang, out var list) && fontRef is not null && Int(fontRef, attr) is var i && i >= 0 && i < list.Count ? list[i] : "";
        var relative = Child(e, "relSz") is { } rel ? Int(rel, "hangul", 100) / 100.0 : 1;
        var underline = Child(e, "underline");
        var strike = Child(e, "strikeout");
        var offset = Child(e, "supscript") is not null ? 1 : Child(e, "subscript") is not null ? -1 : 0;
        return new CharStyle(
            Face("LATIN", "latin"), Face("HANGUL", "hangul"),
            Units.FromCentiPoint(Int(e, "height", 1000)) * relative,
            Bold: Child(e, "bold") is not null,
            Italic: Child(e, "italic") is not null,
            Underline: underline is not null && Attr(underline, "type") is "BOTTOM",
            Strike: strike is not null && Attr(strike, "shape") is { } shape && shape != "NONE" && shape != "3D",
            Color: Color(Attr(e, "textColor")) ?? 0xFF000000,
            Script: offset);
    }

    private static ParaStyle ReadParaPr(XElement e)
    {
        var align = Attr(Child(e, "align"), "horizontal") switch
        {
            "LEFT" => TextAlign.Left,
            "RIGHT" => TextAlign.Right,
            "CENTER" => TextAlign.Center,
            _ => TextAlign.Justify,
        };
        // 여백·줄 간격은 hp:switch 안에 새 단위(hp:case)와 옛 단위(hp:default)로 두 번 들어 있을 수 있다. 앞의 것을 쓴다.
        var margin = e.Descendants().FirstOrDefault(d => d.Name.LocalName == "margin");
        double Margin(string name) => Units.FromHwp(margin is null ? 0 : Int(Child(margin, name), "value"));
        var spacing = e.Descendants().FirstOrDefault(d => d.Name.LocalName == "lineSpacing");
        var value = spacing is null ? 160 : Int(spacing, "value", 160);
        var (kind, lineValue) = Attr(spacing, "type") switch
        {
            "FIXED" => (LineSpacingKind.Fixed, Units.FromHwp(value)),
            "AT_LEAST" => (LineSpacingKind.Minimum, Units.FromHwp(value)),
            "PERCENT" or null => (LineSpacingKind.Percent, (double)value),
            _ => (LineSpacingKind.Percent, 160.0),
        };
        var heading = Child(e, "heading");
        var head = Attr(heading, "type") switch
        {
            "OUTLINE" => HeadKind.Outline,
            "NUMBER" => HeadKind.Number,
            "BULLET" => HeadKind.Bullet,
            _ => HeadKind.None,
        };
        return new ParaStyle(align, Margin("left"), Margin("right"), Margin("intent"), Margin("prev"), Margin("next"), kind, lineValue,
            head, Int(heading, "idRef"), Int(heading, "level"));
    }

    private static BorderFill ReadBorderFill(XElement e)
    {
        BorderLine Line(string name)
        {
            var line = Child(e, name);
            if (line is null || Attr(line, "type") is null or "NONE") return BorderLine.None;
            var width = double.TryParse((Attr(line, "width") ?? "0.12").Split(' ')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var mm) ? mm : 0.12;
            return new BorderLine(Units.FromMillimeter(width), Color(Attr(line, "color")) ?? 0xFF000000);
        }
        var brush = e.Descendants().FirstOrDefault(d => d.Name.LocalName == "winBrush");
        return new BorderFill(Line("leftBorder"), Line("rightBorder"), Line("topBorder"), Line("bottomBorder"), Color(Attr(brush, "faceColor")));
    }

    private List<DocSection> ReadSections()
    {
        var names = _zip.Entries
            .Select(e => e.FullName)
            .Where(n => n.StartsWith("Contents/section", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => int.TryParse(Path.GetFileNameWithoutExtension(n)["section".Length..], out var i) ? i : 0);
        var sections = new List<DocSection>();
        foreach (var name in names)
        {
            if (Load(name)?.Root is not { } root) continue;
            var section = new DocSection(PageSetup.Default);
            if (sections.Count > 0) section.Areas = [.. sections[^1].Areas];
            _section = section;
            foreach (var p in root.Elements().Where(x => x.Name.LocalName == "p"))
                section.Blocks.AddRange(ReadParagraph(p, section));
            if (section.Footnotes.Count > 0) section.Blocks.AddRange([new DocRule(), .. section.Footnotes]);
            sections.Add(section);
        }
        if (_endnotes.Count > 0 && sections.Count > 0) sections[^1].Blocks.AddRange([new DocRule(), .. _endnotes]);
        return sections;
    }

    private List<DocBlock> ReadParagraphs(XElement? container) =>
        container?.Elements().Where(x => x.Name.LocalName == "p").SelectMany(p => ReadParagraph(p, null)).ToList() ?? [];

    private IEnumerable<DocBlock> ReadParagraph(XElement p, DocSection? section)
    {
        var style = _paraStyles.GetValueOrDefault(Attr(p, "paraPrIDRef") ?? "", ParaStyle.Default);
        // 개요 번호를 정하는 secPr이 첫 문단 안에 있으므로, 번호는 문단을 다 읽은 뒤에 센다.
        var blocks = new List<DocBlock>();
        var paragraph = new DocParagraph(style) { PageBreakBefore = Attr(p, "pageBreak") == "1" };
        var lastStyle = CharStyle.Default;

        void FlushParagraph()
        {
            if (paragraph.Inlines.Count > 0) blocks.Add(paragraph);
            paragraph = new DocParagraph(style);
        }

        // 글 속 개체(그림, 띄운 개체)는 문단에 넣고, 흐름에 놓는 표·글상자는 문단을 끊고 그 사이에 둔다.
        void Add(object item)
        {
            if (item is DocInline inline) paragraph.Inlines.Add(inline);
            else if (item is DocBlock block)
            {
                FlushParagraph();
                blocks.Add(block);
            }
        }

        foreach (var run in p.Elements().Where(x => x.Name.LocalName == "run"))
        {
            var charStyle = _charStyles.GetValueOrDefault(Attr(run, "charPrIDRef") ?? "", CharStyle.Default);
            lastStyle = charStyle;
            foreach (var item in run.Elements())
            {
                switch (item.Name.LocalName)
                {
                    case "secPr":
                        if (section is null) break;
                        if (Child(item, "pagePr") is { } pagePr) section.Page = ReadPage(pagePr);
                        if (_numberings.TryGetValue(Attr(item, "outlineShapeIDRef") ?? "", out var outline)) _outline = outline;
                        // 쪽 배경은 양쪽(BOTH) 설정을 쓴다.
                        var pageFill = item.Elements().FirstOrDefault(x => x.Name.LocalName == "pageBorderFill" && Attr(x, "type") is "BOTH" or null);
                        if (pageFill is not null && _borderFills.TryGetValue(Attr(pageFill, "borderFillIDRef") ?? "", out var background) &&
                            (background.Fill is not null || background.Image is not null))
                            section.Background = background;
                        break;
                    case "ctrl":
                        foreach (var inline in ReadControl(item, section, charStyle)) paragraph.Inlines.Add(inline);
                        break;
                    case "t":
                        ReadText(item, charStyle, paragraph);
                        break;
                    case "tbl":
                        Add(DocFloat.Place(Placement(item), ReadTable(item)));
                        break;
                    case "pic":
                        Add(DocFloat.Place(Placement(item), ReadPicture(item)));
                        break;
                    case "rect" or "ellipse" or "polygon" or "container" when item.Descendants().FirstOrDefault(d => d.Name.LocalName == "drawText") is { } drawText:
                        var box = new DocBox();
                        box.Blocks.AddRange(ReadParagraphs(Child(drawText, "subList")));
                        if (box.Blocks.Count > 0) Add(DocFloat.Place(Placement(item), box));
                        break;
                }
            }
        }
        if (paragraph.Inlines.Count == 0 && blocks.Count == 0) paragraph.Inlines.Add(new DocText("", lastStyle));
        if (paragraph.Inlines.Count > 0) blocks.Add(paragraph);
        if (blocks.Count > 0 && blocks[0] is DocParagraph first)
        {
            if (Attr(p, "pageBreak") == "1") first.PageBreakBefore = true;
            if (HeadText(style) is { } headText)
                first.Inlines.Insert(0, new DocText(headText + " ", first.Inlines.OfType<DocText>().FirstOrDefault()?.Style ?? lastStyle));
        }
        return blocks;
    }

    private string? HeadText(ParaStyle style)
    {
        var id = style.HeadId.ToString(CultureInfo.InvariantCulture);
        return style.Head switch
        {
            HeadKind.Outline when _outline is not null => _numberer.Next(_outline, style.HeadLevel),
            HeadKind.Number when _numberings.TryGetValue(id, out var numbering) => _numberer.Next(numbering, style.HeadLevel),
            HeadKind.Bullet when _bullets.TryGetValue(id, out var bullet) => bullet,
            _ => null,
        };
    }

    /// <summary>ctrl 요소 안의 단 설정, 머리말·꼬리말, 쪽 번호, 각주·미주, 자동 번호를 읽는다.</summary>
    private IEnumerable<DocInline> ReadControl(XElement ctrl, DocSection? section, CharStyle style)
    {
        foreach (var item in ctrl.Elements())
        {
            switch (item.Name.LocalName)
            {
                case "colPr" when section is { Columns: 0 }:
                    section.Columns = Math.Max(1, Int(item, "colCount", 1));
                    section.ColumnGap = Units.FromHwp(Attr(item, "sameGap") is { } gap && gap != "0"
                        ? Int(item, "sameGap") : Int(Child(item, "colSz"), "gap"));
                    break;
                case "header" or "footer":
                {
                    var parity = Attr(item, "applyPageType") switch { "EVEN" => PageParity.Even, "ODD" => PageParity.Odd, _ => PageParity.Both };
                    var area = new DocArea(item.Name.LocalName == "header", parity);
                    area.Blocks.AddRange(ReadParagraphs(Child(item, "subList")));
                    _section.Areas.RemoveAll(a => a.IsHeader == area.IsHeader && a.Parity == parity);
                    _section.Areas.Add(area);
                    break;
                }
                case "pageNum":
                {
                    var position = Enum.TryParse<PageNumberPosition>((Attr(item, "pos") ?? "").Replace("_", ""), true, out var p) ? p : PageNumberPosition.BottomCenter;
                    _section.PageNumber = new PageNumberSetup(position, Numberer.ShapeFromName(Attr(item, "formatType")),
                        Attr(item, "sideChar") is { Length: > 0 } side && side != "\0" ? side : "");
                    break;
                }
                case "autoNum":
                {
                    var format = Child(item, "autoNumFormat");
                    var shape = Numberer.ShapeFromName(Attr(format, "type"));
                    if (Attr(item, "numType") == "PAGE") yield return new DocPageNumber(style, shape);
                    else if (Attr(item, "numType") is "FOOTNOTE" or "ENDNOTE" && _noteNumber is { } note)
                        yield return new DocText((Attr(format, "prefixChar") ?? "") + Numberer.Format(note, shape) + (Attr(format, "suffixChar") ?? ""), style);
                    break;
                }
                case "footNote" or "endNote":
                {
                    var endnote = item.Name.LocalName == "endNote";
                    var number = endnote ? ++_endnoteCount : ++_footnoteCount;
                    var outer = _noteNumber;
                    _noteNumber = number;
                    var blocks = ReadParagraphs(Child(item, "subList"));
                    _noteNumber = outer;
                    (endnote ? _endnotes : _section.Footnotes).AddRange(blocks);
                    yield return new DocText($"{number})", style with { Script = 1 });
                    break;
                }
            }
        }
    }

    private static void ReadText(XElement t, CharStyle style, DocParagraph paragraph)
    {
        var buffer = new StringBuilder();
        void Flush()
        {
            if (buffer.Length == 0) return;
            paragraph.Inlines.Add(new DocText(buffer.ToString(), style));
            buffer.Clear();
        }
        foreach (var node in t.Nodes())
        {
            switch (node)
            {
                case XText text:
                    buffer.Append(text.Value);
                    break;
                case XElement { Name.LocalName: "tab" }:
                    buffer.Append('\t');
                    break;
                case XElement { Name.LocalName: "lineBreak" }:
                    Flush();
                    paragraph.Inlines.Add(new DocLineBreak());
                    break;
                case XElement { Name.LocalName: "nbSpace" or "fwSpace" }:
                    buffer.Append(' ');
                    break;
                case XElement { Name.LocalName: "hyphen" }:
                    buffer.Append('-');
                    break;
                case XElement other:
                    // 형광펜·변경 추적 표시 같은 요소 안에도 글자가 들어 있을 수 있다.
                    buffer.Append(string.Concat(other.DescendantNodes().OfType<XText>().Select(x => x.Value)));
                    break;
            }
        }
        Flush();
    }

    private static PageSetup ReadPage(XElement pagePr)
    {
        double width = Units.FromHwp(Int(pagePr, "width", 59528)), height = Units.FromHwp(Int(pagePr, "height", 84188));
        // WIDELY가 세로, NARROWLY가 가로다. 크기는 세로 기준으로 적혀 있다.
        if (Attr(pagePr, "landscape") == "NARROWLY") (width, height) = (height, width);
        var m = Child(pagePr, "margin");
        double M(string name) => Units.FromHwp(m is null ? 0 : Int(m, name));
        return new PageSetup(width, height, new Thickness(M("left") + M("gutter"), M("top") + M("header"), M("right"), M("bottom") + M("footer")),
            M("top"), M("bottom"));
    }

    /// <summary>개체의 자리(hp:pos)와 크기(hp:sz), 글과의 배치(textWrap). 글자처럼 다루는 개체면 null이다.</summary>
    private static ObjectPlacement? Placement(XElement item)
    {
        if (Child(item, "pos") is not { } pos || Attr(pos, "treatAsChar") is not "0") return null;
        var size = Child(item, "sz") ?? Child(item, "curSz");
        var wrap = Attr(item, "textWrap") switch
        {
            "TOP_AND_BOTTOM" => ObjectWrap.TopAndBottom,
            "BEHIND_TEXT" => ObjectWrap.BehindText,
            "IN_FRONT_OF_TEXT" => ObjectWrap.InFrontOfText,
            _ => ObjectWrap.Square,
        };
        return new ObjectPlacement(
            Base(Attr(pos, "vertRelTo")), Align(Attr(pos, "vertAlign")), Units.FromHwp(Int(pos, "vertOffset")),
            Base(Attr(pos, "horzRelTo")), Align(Attr(pos, "horzAlign")), Units.FromHwp(Int(pos, "horzOffset")),
            Units.FromHwp(Int(size, "width")), Units.FromHwp(Int(size, "height")), wrap);

        static ObjectBase Base(string? value) => value switch
        {
            "PAPER" => ObjectBase.Paper,
            "PAGE" => ObjectBase.Page,
            "COLUMN" => ObjectBase.Column,
            _ => ObjectBase.Paragraph,
        };
        // 안쪽·바깥쪽은 홀짝 쪽을 가리지 않고 위·왼쪽과 아래·오른쪽으로 본다.
        static ObjectAlign Align(string? value) => value switch
        {
            "CENTER" => ObjectAlign.Center,
            "BOTTOM" or "RIGHT" or "OUTSIDE" => ObjectAlign.End,
            _ => ObjectAlign.Start,
        };
    }

    private DocTable ReadTable(XElement tbl)
    {
        var table = new DocTable();
        var cells = new List<DocCell>();
        foreach (var tr in tbl.Elements().Where(x => x.Name.LocalName == "tr"))
        {
            foreach (var tc in tr.Elements().Where(x => x.Name.LocalName == "tc"))
            {
                var addr = Child(tc, "cellAddr");
                var span = Child(tc, "cellSpan");
                var size = Child(tc, "cellSz");
                var subList = Child(tc, "subList");
                var margin = Child(tc, "cellMargin");
                var cell = new DocCell
                {
                    Column = Int(addr, "colAddr"),
                    Row = Int(addr, "rowAddr"),
                    ColumnSpan = Math.Max(1, Int(span, "colSpan", 1)),
                    RowSpan = Math.Max(1, Int(span, "rowSpan", 1)),
                    Width = Units.FromHwp(Int(size, "width")),
                    Height = Units.FromHwp(Int(size, "height")),
                    VerticalAlign = Attr(subList, "vertAlign") switch { "CENTER" => VerticalAlign.Center, "BOTTOM" => VerticalAlign.Bottom, _ => VerticalAlign.Top },
                    Padding = new Thickness(Units.FromHwp(Int(margin, "left", 510)), Units.FromHwp(Int(margin, "top", 141)),
                        Units.FromHwp(Int(margin, "right", 510)), Units.FromHwp(Int(margin, "bottom", 141))),
                    Border = _borderFills.GetValueOrDefault(Attr(tc, "borderFillIDRef") ?? "", BorderFill.None),
                };
                cell.Blocks.AddRange(ReadParagraphs(subList));
                cells.Add(cell);
            }
        }
        var columns = Math.Max(Int(tbl, "colCnt"), cells.Count == 0 ? 0 : cells.Max(c => c.Column + c.ColumnSpan));
        table.ColumnWidths.AddRange(Units.ColumnWidths(columns, cells));
        foreach (var row in cells.GroupBy(c => c.Row).OrderBy(g => g.Key))
            table.Rows.Add(row.OrderBy(c => c.Column).ToList());
        if (Child(tbl, "caption") is { } caption) table.Caption.AddRange(ReadParagraphs(Child(caption, "subList")));
        return table;
    }

    private DocImage ReadPicture(XElement pic)
    {
        var size = Child(pic, "sz") ?? Child(pic, "curSz");
        return new DocImage(ReadBinary(pic), Units.FromHwp(Int(size, "width")), Units.FromHwp(Int(size, "height")));
    }

    /// <summary>요소 안의 첫 그림(img)이 가리키는 BinData를 읽는다.</summary>
    private byte[]? ReadBinary(XElement? owner)
    {
        var img = owner?.Descendants().FirstOrDefault(d => d.Name.LocalName == "img");
        if (Attr(img, "binaryItemIDRef") is not { } id || !_binItems.TryGetValue(id, out var href) || _zip.GetEntry(href) is not { } entry)
            return null;
        using var stream = entry.Open();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private static IEnumerable<XElement> Elements(XElement root, string localName) =>
        root.Descendants().Where(e => e.Name.LocalName == localName);

    private static XElement? Child(XElement? e, string localName) =>
        e?.Elements().FirstOrDefault(x => x.Name.LocalName == localName);

    private static string? Attr(XElement? e, string localName) =>
        e?.Attributes().FirstOrDefault(a => a.Name.LocalName == localName)?.Value;

    private static int Int(XElement? e, string localName, int fallback = 0) =>
        int.TryParse(Attr(e, localName), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    private static uint? Color(string? text)
    {
        if (text is null || text.Length != 7 || text[0] != '#') return null;
        return uint.TryParse(text.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb) ? 0xFF000000 | rgb : null;
    }
}
