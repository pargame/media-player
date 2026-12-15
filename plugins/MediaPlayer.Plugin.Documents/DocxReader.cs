using MediaPlayer.Core;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Xml.Linq;

namespace MediaPlayer.Plugin.Documents;

/// <summary>
/// Word 문서(.docx, Office Open XML)를 읽어 공통 모델로 옮긴다. 스타일 상속, 번호 매기기, 표(셀 합치기·테두리·배경),
/// 그림, 글상자의 글, 머리말·꼬리말과 쪽 번호, 각주·미주, 구역별 쪽 크기·여백·단을 따른다.
/// 떠 있는 그림과 글상자는 위치를 따르지 않고 놓인 문단 자리에 넣는다.
/// </summary>
internal sealed class DocxReader
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace Wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private static readonly XNamespace V = "urn:schemas-microsoft-com:vml";
    private static readonly XNamespace Mc = "http://schemas.openxmlformats.org/markup-compatibility/2006";
    private static readonly XNamespace M = "http://schemas.openxmlformats.org/officeDocument/2006/math";
    private static readonly XNamespace PackageRels = "http://schemas.openxmlformats.org/package/2006/relationships";

    // Word가 아무 값도 적지 않았을 때의 기본값: 10pt, 맑은 고딕 계열.
    private static readonly CharStyle BaseChar = new("", "", 10 * 96.0 / 72, false, false, false, false, 0xFF000000, 0);

    private readonly ZipArchive _zip;
    private readonly Dictionary<string, XElement> _styles = [];
    private readonly Dictionary<string, Dictionary<string, string>> _rels = [];
    private readonly Dictionary<string, XElement> _footnotes = [];
    private readonly Dictionary<string, XElement> _endnotes = [];
    private readonly Dictionary<string, (XElement Abstract, XElement Num)> _numbering = [];
    private readonly Dictionary<string, NumberingDef> _numberingDefs = [];
    private readonly Numberer _numberer = new();
    private readonly List<DocBlock> _endnoteBlocks = [];
    private XElement? _defaultRun;
    private XElement? _defaultParagraph;
    private string? _defaultParagraphStyle;
    private string? _defaultTableStyle;
    private string _minorLatin = "", _minorHangul = "", _majorLatin = "", _majorHangul = "";
    private bool _evenAndOddHeaders;
    private int _footnoteCount;
    private int _endnoteCount;
    private DocSection? _section;

    // 문단 하나를 읽는 동안의 상태: 어느 부분(본문, 머리말…)의 관계 파일로 그림을 찾을지, 지금 읽는 각주 번호.
    private string _part = "word/document.xml";
    private string? _noteMark;

    private DocxReader(ZipArchive zip) => _zip = zip;

    public static List<DocSection> Read(string path)
    {
        using var zip = new ZipArchive(SharedFile.OpenRead(path), ZipArchiveMode.Read);
        return new DocxReader(zip).ReadDocument();
    }

    private List<DocSection> ReadDocument()
    {
        var document = Load("word/document.xml") ?? throw new InvalidDataException("Word 문서가 아니에요");
        ReadTheme();
        ReadStyles();
        ReadNumbering();
        ReadNotes("word/footnotes.xml", "footnote", _footnotes);
        ReadNotes("word/endnotes.xml", "endnote", _endnotes);
        _evenAndOddHeaders = Load("word/settings.xml")?.Root?.Element(W + "evenAndOddHeaders") is { } even && On(even);

        var body = document.Root?.Element(W + "body") ?? throw new InvalidDataException("문서에 본문이 없어요");
        uint? background = Color(document.Root.Element(W + "background")?.Attribute(W + "color")?.Value);
        var sections = new List<DocSection>();
        var blocks = new List<DocBlock>();
        List<DocArea> areas = [];
        _section = new DocSection(PageSetup.Default);

        void Finish(XElement? sectPr)
        {
            var section = _section!;
            if (sectPr is not null) ApplySection(section, sectPr, ref areas);
            else section.Areas = areas;
            if (background is { } color) section.Background = new BorderFill(BorderLine.None, BorderLine.None, BorderLine.None, BorderLine.None, color);
            section.Blocks.AddRange(blocks);
            if (section.Footnotes.Count > 0) section.Blocks.AddRange([new DocRule(), .. section.Footnotes]);
            sections.Add(section);
            blocks = [];
            _section = new DocSection(section.Page);
        }

        foreach (var element in Flatten(body.Elements()))
        {
            if (element.Name == W + "sectPr") continue;
            blocks.AddRange(ReadBlock(element));
            // 문단 속 구역 설정은 그 문단까지를 한 구역으로 끝낸다.
            if (element.Name == W + "p" && element.Element(W + "pPr")?.Element(W + "sectPr") is { } sectPr) Finish(sectPr);
        }
        Finish(body.Element(W + "sectPr"));
        if (_endnoteBlocks.Count > 0) sections[^1].Blocks.AddRange([new DocRule(), .. _endnoteBlocks]);
        // 마지막 구역 설정 문단 뒤에 남는 빈 구역은 버린다.
        if (sections.Count > 1 && sections[^1].Blocks.Count == 0) sections.RemoveAt(sections.Count - 1);
        return sections;
    }

    /// <summary>내용 컨트롤(sdt), 변경 내용(ins), 사용자 XML로 감싼 블록은 감싼 것을 벗겨 낸다.</summary>
    private static IEnumerable<XElement> Flatten(IEnumerable<XElement> elements)
    {
        foreach (var element in elements)
        {
            if (element.Name == W + "sdt")
            {
                foreach (var inner in Flatten(element.Element(W + "sdtContent")?.Elements() ?? [])) yield return inner;
            }
            else if (element.Name == W + "customXml" || element.Name == W + "ins" || element.Name == W + "smartTag")
            {
                foreach (var inner in Flatten(element.Elements())) yield return inner;
            }
            else if (element.Name == Mc + "AlternateContent")
            {
                foreach (var inner in Flatten(Choose(element))) yield return inner;
            }
            else yield return element;
        }
    }

    /// <summary>호환용 대체 내용은 새 형식(Choice)을 먼저 쓰고, 없으면 예전 형식(Fallback)을 쓴다.</summary>
    private static IEnumerable<XElement> Choose(XElement alternate) =>
        (alternate.Element(Mc + "Choice") ?? alternate.Element(Mc + "Fallback"))?.Elements() ?? [];

    private IEnumerable<DocBlock> ReadBlock(XElement element)
    {
        if (element.Name == W + "p") return ReadParagraph(element);
        if (element.Name == W + "tbl") return [ReadTable(element)];
        return [];
    }

    private List<DocBlock> ReadBlocks(IEnumerable<XElement> elements) => Flatten(elements).SelectMany(ReadBlock).ToList();

    private XDocument? Load(string part)
    {
        var entry = _zip.GetEntry(part);
        if (entry is null) return null;
        using var stream = entry.Open();
        return XDocument.Load(stream);
    }

    private byte[]? LoadBytes(string part)
    {
        var entry = _zip.GetEntry(part);
        if (entry is null) return null;
        using var stream = entry.Open();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    /// <summary>부분(part)의 관계 id가 가리키는 다른 부분의 zip 경로.</summary>
    private string? Target(string part, string? id)
    {
        if (id is null) return null;
        if (!_rels.TryGetValue(part, out var map))
        {
            map = [];
            var folder = Path.GetDirectoryName(part)!.Replace('\\', '/');
            var relsPath = $"{folder}/_rels/{Path.GetFileName(part)}.rels";
            foreach (var rel in Load(relsPath)?.Root?.Elements(PackageRels + "Relationship") ?? [])
            {
                if (rel.Attribute("TargetMode")?.Value == "External") continue;
                var target = rel.Attribute("Target")?.Value ?? "";
                map[rel.Attribute("Id")?.Value ?? ""] = target.StartsWith('/') ? target.TrimStart('/') : Normalize($"{folder}/{target}");
            }
            _rels[part] = map;
        }
        return map.GetValueOrDefault(id);
    }

    private static string Normalize(string path)
    {
        var parts = new List<string>();
        foreach (var piece in path.Split('/'))
        {
            if (piece == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
            else if (piece is not ("." or "")) parts.Add(piece);
        }
        return string.Join('/', parts);
    }

    private void ReadTheme()
    {
        var theme = Load(Target("word/document.xml", RelationshipId("theme")) ?? "word/theme/theme1.xml");
        var fonts = theme?.Descendants(A + "fontScheme").FirstOrDefault();
        if (fonts is null) return;
        (string Latin, string Hangul) Pick(XElement? font) => (
            font?.Element(A + "latin")?.Attribute("typeface")?.Value ?? "",
            font?.Elements(A + "font").FirstOrDefault(f => f.Attribute("script")?.Value == "Hang")?.Attribute("typeface")?.Value
            ?? font?.Element(A + "ea")?.Attribute("typeface")?.Value ?? "");
        (_minorLatin, _minorHangul) = Pick(fonts.Element(A + "minorFont"));
        (_majorLatin, _majorHangul) = Pick(fonts.Element(A + "majorFont"));
    }

    private string? RelationshipId(string typeSuffix)
    {
        foreach (var rel in Load("word/_rels/document.xml.rels")?.Root?.Elements(PackageRels + "Relationship") ?? [])
            if (rel.Attribute("Type")?.Value.EndsWith("/" + typeSuffix) == true) return rel.Attribute("Id")?.Value;
        return null;
    }

    private void ReadStyles()
    {
        var root = Load("word/styles.xml")?.Root;
        if (root is null) return;
        var defaults = root.Element(W + "docDefaults");
        _defaultRun = defaults?.Element(W + "rPrDefault")?.Element(W + "rPr");
        _defaultParagraph = defaults?.Element(W + "pPrDefault")?.Element(W + "pPr");
        foreach (var style in root.Elements(W + "style"))
        {
            var id = style.Attribute(W + "styleId")?.Value;
            if (id is null) continue;
            _styles[id] = style;
            if (style.Attribute(W + "default") is { } isDefault && On(isDefault))
            {
                var type = style.Attribute(W + "type")?.Value;
                if (type == "paragraph") _defaultParagraphStyle = id;
                else if (type == "table") _defaultTableStyle = id;
            }
        }
    }

    /// <summary>스타일과 그 바탕 스타일들을 바탕부터 차례로 돌려준다.</summary>
    private IEnumerable<XElement> StyleChain(string? id)
    {
        var chain = new List<XElement>();
        while (id is not null && _styles.TryGetValue(id, out var style) && !chain.Contains(style) && chain.Count < 20)
        {
            chain.Add(style);
            id = style.Element(W + "basedOn")?.Attribute(W + "val")?.Value;
        }
        chain.Reverse();
        return chain;
    }

    private void ReadNumbering()
    {
        var root = Load("word/numbering.xml")?.Root;
        if (root is null) return;
        var abstracts = root.Elements(W + "abstractNum")
            .Where(a => a.Attribute(W + "abstractNumId") is not null)
            .GroupBy(a => a.Attribute(W + "abstractNumId")!.Value)
            .ToDictionary(g => g.Key, g => g.First());
        foreach (var num in root.Elements(W + "num"))
        {
            var id = num.Attribute(W + "numId")?.Value;
            var abstractId = num.Element(W + "abstractNumId")?.Attribute(W + "val")?.Value;
            if (id is null || abstractId is null || !abstracts.TryGetValue(abstractId, out var abstractNum)) continue;
            // 다른 번호 정의를 가리키기만 하는 정의(numStyleLink)는 그 스타일의 정의를 따라간다.
            if (abstractNum.Element(W + "numStyleLink")?.Attribute(W + "val")?.Value is { } link &&
                _styles.GetValueOrDefault(link)?.Element(W + "pPr")?.Element(W + "numPr")?.Element(W + "numId")?.Attribute(W + "val")?.Value is { } linked &&
                root.Elements(W + "num").FirstOrDefault(n => n.Attribute(W + "numId")?.Value == linked)?.Element(W + "abstractNumId")?.Attribute(W + "val")?.Value is { } linkedAbstract &&
                abstracts.TryGetValue(linkedAbstract, out var target))
                abstractNum = target;
            _numbering[id] = (abstractNum, num);
        }
    }

    private XElement? Level(string numId, int level) =>
        _numbering.TryGetValue(numId, out var entry)
            ? entry.Abstract.Elements(W + "lvl").FirstOrDefault(l => Int(l.Attribute(W + "ilvl")) == level)
            : null;

    private NumberingDef? Definition(string numId)
    {
        if (_numberingDefs.TryGetValue(numId, out var cached)) return cached;
        if (!_numbering.TryGetValue(numId, out var entry)) return null;
        var formats = new string[9];
        var shapes = new int[9];
        var starts = new int[9];
        for (var level = 0; level < 9; level++)
        {
            var lvl = entry.Abstract.Elements(W + "lvl").FirstOrDefault(l => Int(l.Attribute(W + "ilvl")) == level);
            var text = lvl?.Element(W + "lvlText")?.Attribute(W + "val")?.Value ?? "";
            formats[level] = System.Text.RegularExpressions.Regex.Replace(text, "%([1-9])", "^$1");
            shapes[level] = Shape(lvl?.Element(W + "numFmt")?.Attribute(W + "val")?.Value);
            starts[level] = Int(lvl?.Element(W + "start")?.Attribute(W + "val")) ?? 1;
            var over = entry.Num.Elements(W + "lvlOverride").FirstOrDefault(o => Int(o.Attribute(W + "ilvl")) == level);
            if (Int(over?.Element(W + "startOverride")?.Attribute(W + "val")) is { } start) starts[level] = start;
        }
        return _numberingDefs[numId] = new NumberingDef(formats, shapes, starts);
    }

    private static int Shape(string? format) => format switch
    {
        "decimalEnclosedCircle" or "decimalEnclosedCircleChinese" => 1,
        "upperRoman" => 2,
        "lowerRoman" => 3,
        "upperLetter" => 4,
        "lowerLetter" => 5,
        "ganada" => 8,
        "chosung" => 10,
        "koreanDigital" or "koreanCounting" or "koreanLegal" or "koreanDigital2" => 12,
        "ideographDigital" or "chineseCounting" or "japaneseCounting" or "chineseCountingThousand" => 13,
        _ => 0,
    };

    /// <summary>글머리표 글꼴(Symbol, Wingdings)의 사용자 영역 글자를 흔한 유니코드 기호로 바꾼다.</summary>
    private static string BulletText(string text) => text switch
    {
        "" or "" or "" or "·" => "•",
        "o" or "" => "◦",
        "" or "" => "▪",
        "" => "➢",
        "" => "❖",
        "" => "✓",
        "" => "□",
        _ => text.Length == 1 && text[0] >= '' ? "•" : text,
    };

    private void ReadNotes(string part, string name, Dictionary<string, XElement> target)
    {
        foreach (var note in Load(part)?.Root?.Elements(W + name) ?? [])
        {
            // 구분선 같은 특수 각주(type 속성이 있음)는 본문 각주가 아니다.
            if (note.Attribute(W + "type") is not null) continue;
            if (note.Attribute(W + "id")?.Value is { } id) target[id] = note;
        }
    }

    private void ApplySection(DocSection section, XElement sectPr, ref List<DocArea> areas)
    {
        var size = sectPr.Element(W + "pgSz");
        var margin = sectPr.Element(W + "pgMar");
        double Twip(XElement? e, string attribute, double fallback) =>
            Double(e?.Attribute(W + attribute)) is { } value ? Units.FromTwip(Math.Abs(value)) : fallback;
        var width = Twip(size, "w", 794);
        var height = Twip(size, "h", 1123);
        var top = Twip(margin, "top", 96);
        var bottom = Twip(margin, "bottom", 96);
        section.Page = new PageSetup(width, height,
            new Thickness(Twip(margin, "left", 96), top, Twip(margin, "right", 96), bottom),
            Math.Min(Twip(margin, "header", 48), top), Math.Min(Twip(margin, "footer", 48), bottom));

        var columns = sectPr.Element(W + "cols");
        section.Columns = Int(columns?.Attribute(W + "num")) ?? 1;
        section.ColumnGap = Twip(columns, "space", 48);

        // 머리말·꼬리말을 따로 정하지 않은 구역은 앞 구역 것을 이어 쓴다.
        var references = sectPr.Elements().Where(e => e.Name == W + "headerReference" || e.Name == W + "footerReference").ToList();
        if (references.Count > 0)
        {
            var found = new List<DocArea>();
            foreach (var reference in references)
            {
                var type = reference.Attribute(W + "type")?.Value ?? "default";
                if (type == "first" || type == "even" && !_evenAndOddHeaders) continue;
                var part = Target("word/document.xml", reference.Attribute(R + "id")?.Value);
                if (part is null || Load(part)?.Root is not { } root) continue;
                var area = new DocArea(reference.Name == W + "headerReference", type == "even" ? PageParity.Even : PageParity.Both);
                var previous = _part;
                _part = part;
                try { area.Blocks.AddRange(ReadBlocks(root.Elements())); }
                finally { _part = previous; }
                found.Add(area);
            }
            // 짝수 쪽 전용이 있으면 기본 것은 홀수 쪽에만 쓴다.
            areas = found.Select(a => a.Parity == PageParity.Both && found.Any(o => o.IsHeader == a.IsHeader && o.Parity == PageParity.Even)
                ? Reparent(a, PageParity.Odd) : a).ToList();
        }
        section.Areas = areas;
    }

    private static DocArea Reparent(DocArea source, PageParity parity)
    {
        var area = new DocArea(source.IsHeader, parity);
        area.Blocks.AddRange(source.Blocks);
        return area;
    }

    // 문단 모양을 스타일 상속 순서대로 쌓아 가며 계산한다.
    private sealed class ParaProps
    {
        public TextAlign Align = TextAlign.Left;
        public double Left, Right, FirstLine, Hanging, Before, After;
        public LineSpacingKind LineKind = LineSpacingKind.Percent;
        public double LineValue = 115;
        public string? NumId;
        public int Level;
        public bool PageBreakBefore;
        public bool HasIndent;
    }

    private void ApplyParagraphProps(ParaProps props, XElement? pPr)
    {
        if (pPr is null) return;
        if (pPr.Element(W + "jc")?.Attribute(W + "val")?.Value is { } jc)
        {
            props.Align = jc switch
            {
                "center" => TextAlign.Center,
                "right" or "end" => TextAlign.Right,
                "both" or "distribute" or "lowKashida" or "mediumKashida" or "highKashida" or "thaiDistribute" => TextAlign.Justify,
                _ => TextAlign.Left,
            };
        }
        if (pPr.Element(W + "ind") is { } ind)
        {
            props.HasIndent = true;
            if (Double(ind.Attribute(W + "left") ?? ind.Attribute(W + "start")) is { } left) props.Left = Units.FromTwip(left);
            if (Double(ind.Attribute(W + "right") ?? ind.Attribute(W + "end")) is { } right) props.Right = Units.FromTwip(right);
            if (Double(ind.Attribute(W + "firstLine")) is { } first) { props.FirstLine = Units.FromTwip(first); props.Hanging = 0; }
            if (Double(ind.Attribute(W + "hanging")) is { } hanging) { props.Hanging = Units.FromTwip(hanging); props.FirstLine = 0; }
        }
        if (pPr.Element(W + "spacing") is { } spacing)
        {
            if (Double(spacing.Attribute(W + "before")) is { } before) props.Before = Units.FromTwip(before);
            if (Double(spacing.Attribute(W + "after")) is { } after) props.After = Units.FromTwip(after);
            if (spacing.Attribute(W + "beforeAutospacing") is { } autoBefore && On(autoBefore)) props.Before = 18.7;
            if (spacing.Attribute(W + "afterAutospacing") is { } autoAfter && On(autoAfter)) props.After = 18.7;
            if (Double(spacing.Attribute(W + "line")) is { } line)
            {
                switch (spacing.Attribute(W + "lineRule")?.Value)
                {
                    case "exact":
                        props.LineKind = LineSpacingKind.Fixed;
                        props.LineValue = Units.FromTwip(line);
                        break;
                    case "atLeast":
                        props.LineKind = LineSpacingKind.Minimum;
                        props.LineValue = Units.FromTwip(line);
                        break;
                    default:
                        // Word의 한 줄(240)은 글자 크기의 약 1.15배 높이다.
                        props.LineKind = LineSpacingKind.Percent;
                        props.LineValue = line / 240 * 115;
                        break;
                }
            }
        }
        if (pPr.Element(W + "pageBreakBefore") is { } pageBreak) props.PageBreakBefore = On(pageBreak);
        if (pPr.Element(W + "numPr") is { } numPr)
        {
            if (numPr.Element(W + "numId")?.Attribute(W + "val")?.Value is { } numId) props.NumId = numId;
            if (Int(numPr.Element(W + "ilvl")?.Attribute(W + "val")) is { } level) props.Level = level;
        }
    }

    private (ParaProps Props, CharStyle Char) ParagraphStyle(XElement? pPr)
    {
        var props = new ParaProps();
        var style = ApplyRunProps(BaseChar, _defaultRun);
        ApplyParagraphProps(props, _defaultParagraph);
        var styleId = pPr?.Element(W + "pStyle")?.Attribute(W + "val")?.Value ?? _defaultParagraphStyle;
        foreach (var source in StyleChain(styleId))
        {
            ApplyParagraphProps(props, source.Element(W + "pPr"));
            style = ApplyRunProps(style, source.Element(W + "rPr"));
        }
        // 번호 수준의 들여쓰기는 스타일보다 앞서고, 문단에 직접 준 들여쓰기보다는 뒤진다.
        var direct = new ParaProps { NumId = props.NumId, Level = props.Level };
        ApplyParagraphProps(direct, pPr);
        props.NumId = direct.NumId;
        props.Level = direct.Level;
        if (props.NumId is { } numId && numId != "0" && Level(numId, props.Level)?.Element(W + "pPr") is { } levelPPr)
        {
            var hasIndent = props.HasIndent;
            ApplyParagraphProps(props, levelPPr);
            props.HasIndent |= hasIndent;
        }
        ApplyParagraphProps(props, pPr);
        return (props, style);
    }

    // Word의 왼쪽 여백은 둘째 줄부터의 자리이고 내어쓰기만큼 첫 줄이 왼쪽으로 나온다.
    // 공통 모델은 한글처럼 첫 줄 자리를 왼쪽 여백으로 보므로 내어쓰기만큼 당겨 둔다.
    private static ParaStyle ToParaStyle(ParaProps props) => new(
        props.Align, props.Hanging > 0 ? props.Left - props.Hanging : props.Left, props.Right,
        props.FirstLine > 0 ? props.FirstLine : -props.Hanging,
        props.Before, props.After, props.LineKind, props.LineValue);

    private CharStyle ApplyRunProps(CharStyle style, XElement? rPr)
    {
        if (rPr is null) return style;
        if (rPr.Element(W + "rStyle")?.Attribute(W + "val")?.Value is { } characterStyle)
            foreach (var source in StyleChain(characterStyle)) style = ApplyRunProps(style, source.Element(W + "rPr"));

        if (rPr.Element(W + "rFonts") is { } fonts)
        {
            var latin = fonts.Attribute(W + "ascii")?.Value ?? fonts.Attribute(W + "hAnsi")?.Value ?? ThemeFont(fonts.Attribute(W + "asciiTheme")?.Value);
            var hangul = fonts.Attribute(W + "eastAsia")?.Value ?? ThemeFont(fonts.Attribute(W + "eastAsiaTheme")?.Value);
            if (!string.IsNullOrEmpty(latin)) style = style with { LatinFont = latin };
            if (!string.IsNullOrEmpty(hangul)) style = style with { HangulFont = hangul };
        }
        if (Double(rPr.Element(W + "sz")?.Attribute(W + "val")) is { } halfPoints) style = style with { Size = halfPoints / 2 * 96 / 72 };
        if (rPr.Element(W + "b") is { } bold) style = style with { Bold = On(bold) };
        if (rPr.Element(W + "i") is { } italic) style = style with { Italic = On(italic) };
        if (rPr.Element(W + "u")?.Attribute(W + "val")?.Value is { } underline) style = style with { Underline = underline != "none" };
        if (rPr.Element(W + "strike") is { } strike) style = style with { Strike = On(strike) };
        if (rPr.Element(W + "dstrike") is { } doubleStrike && On(doubleStrike)) style = style with { Strike = true };
        if (Color(rPr.Element(W + "color")?.Attribute(W + "val")?.Value) is { } color) style = style with { Color = color };
        if (rPr.Element(W + "vertAlign")?.Attribute(W + "val")?.Value is { } vertical)
            style = style with { Script = vertical switch { "superscript" => 1, "subscript" => -1, _ => 0 } };
        if (rPr.Element(W + "highlight")?.Attribute(W + "val")?.Value is { } highlight) style = style with { Background = Highlight(highlight) };
        else if (Color(rPr.Element(W + "shd")?.Attribute(W + "fill")?.Value) is { } shade) style = style with { Background = shade };
        return style;
    }

    private string? ThemeFont(string? theme) => theme switch
    {
        null => null,
        _ when theme.StartsWith("major") => theme.EndsWith("EastAsia") ? _majorHangul : _majorLatin,
        _ => theme.EndsWith("EastAsia") ? _minorHangul : _minorLatin,
    };

    private static uint? Highlight(string name) => name switch
    {
        "yellow" => 0xFFFFFF00, "green" => 0xFF00FF00, "cyan" => 0xFF00FFFF, "magenta" => 0xFFFF00FF,
        "blue" => 0xFF0000FF, "red" => 0xFFFF0000, "darkBlue" => 0xFF000080, "darkCyan" => 0xFF008080,
        "darkGreen" => 0xFF008000, "darkMagenta" => 0xFF800080, "darkRed" => 0xFF800000, "darkYellow" => 0xFF808000,
        "darkGray" => 0xFF808080, "lightGray" => 0xFFC0C0C0, "black" => 0xFF000000, "white" => 0xFFFFFFFF,
        _ => null,
    };

    private List<DocBlock> ReadParagraph(XElement p)
    {
        var pPr = p.Element(W + "pPr");
        var (props, baseChar) = ParagraphStyle(pPr);
        var output = new List<DocBlock>();
        var current = new DocParagraph(ToParaStyle(props)) { PageBreakBefore = props.PageBreakBefore };
        var boxes = new List<DocBlock>();

        // 문단 표시(¶)의 글자 모양은 빈 문단의 높이를 정한다.
        var markStyle = ApplyRunProps(baseChar, pPr?.Element(W + "rPr"));
        var state = new FieldState();
        ReadInlines(p.Elements(), baseChar, output, boxes, state, ref current);

        if (current.Inlines.Count == 0) current.Inlines.Add(new DocText("", markStyle));
        output.Add(current);

        if (props.NumId is { } numId && numId != "0" && Definition(numId) is { } definition && output.OfType<DocParagraph>().FirstOrDefault() is { } first)
        {
            var level = Math.Clamp(props.Level, 0, 8);
            var lvl = Level(numId, level);
            var headStyle = ApplyRunProps(baseChar, lvl?.Element(W + "rPr"));
            var head = lvl?.Element(W + "numFmt")?.Attribute(W + "val")?.Value switch
            {
                "bullet" => BulletText(lvl.Element(W + "lvlText")?.Attribute(W + "val")?.Value ?? ""),
                "none" => "",
                _ => _numberer.Next(definition, level),
            };
            if (head.Length > 0)
            {
                // 글머리 기호 글꼴(Symbol 등)은 바꾼 유니코드 기호를 그리지 못하므로 본문 글꼴로 그린다.
                if (head is "•" or "◦" or "▪" or "➢" or "❖" or "✓" or "□") headStyle = headStyle with { LatinFont = baseChar.LatinFont, HangulFont = baseChar.HangulFont };
                first.Inlines.Insert(0, new DocText(head + " ", headStyle));
            }
        }
        output.AddRange(boxes);
        return output;
    }

    /// <summary>복합 필드(fldChar)를 읽는 동안의 상태. PAGE 필드는 결과 글자 대신 쪽 번호로 바꾼다.</summary>
    private sealed class FieldState
    {
        public int Depth;
        public bool InInstruction;
        public string Instruction = "";
        public bool SkipResult;
    }

    private void ReadInlines(IEnumerable<XElement> elements, CharStyle baseChar,
        List<DocBlock> output, List<DocBlock> boxes, FieldState field, ref DocParagraph current)
    {
        foreach (var element in elements)
        {
            var name = element.Name;
            if (name == W + "r")
                ReadRun(element, baseChar, output, boxes, field, ref current);
            else if (name == W + "hyperlink" || name == W + "ins" || name == W + "moveTo" || name == W + "smartTag" ||
                     name == W + "customXml" || name == W + "bdo" || name == W + "dir")
                ReadInlines(element.Elements(), baseChar, output, boxes, field, ref current);
            else if (name == W + "sdt")
                ReadInlines(element.Element(W + "sdtContent")?.Elements() ?? [], baseChar, output, boxes, field, ref current);
            else if (name == W + "fldSimple")
            {
                if (IsPageField(element.Attribute(W + "instr")?.Value))
                    current.Inlines.Add(new DocPageNumber(ApplyRunProps(baseChar, element.Descendants(W + "rPr").FirstOrDefault()), 0));
                else ReadInlines(element.Elements(), baseChar, output, boxes, field, ref current);
            }
            else if (name == Mc + "AlternateContent")
                ReadInlines(Choose(element), baseChar, output, boxes, field, ref current);
            else if (name == M + "oMath" || name == M + "oMathPara")
                current.Inlines.Add(new DocText(string.Concat(element.Descendants(M + "t").Select(t => t.Value)), baseChar with { Italic = true }));
        }
    }

    private static bool IsPageField(string? instruction) =>
        instruction?.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Equals("PAGE", StringComparison.OrdinalIgnoreCase) == true;

    private void ReadRun(XElement run, CharStyle baseChar, List<DocBlock> output, List<DocBlock> boxes, FieldState field, ref DocParagraph current)
    {
        var rPr = run.Element(W + "rPr");
        if (rPr?.Element(W + "vanish") is { } hidden && On(hidden)) return;
        var style = ApplyRunProps(baseChar, rPr);
        var caps = rPr?.Element(W + "caps") is { } capsElement && On(capsElement);

        foreach (var child in run.Elements())
        {
            var name = child.Name.LocalName;
            if (child.Name.Namespace == W && name == "fldChar")
            {
                switch (child.Attribute(W + "fldCharType")?.Value)
                {
                    case "begin":
                        field.Depth++;
                        if (field.Depth == 1) { field.InInstruction = true; field.Instruction = ""; }
                        break;
                    case "separate":
                        if (field.Depth == 1)
                        {
                            field.InInstruction = false;
                            if (IsPageField(field.Instruction))
                            {
                                current.Inlines.Add(new DocPageNumber(style, 0));
                                field.SkipResult = true;
                            }
                        }
                        break;
                    case "end":
                        if (field.Depth == 1)
                        {
                            // 결과 없이 끝난 PAGE 필드도 쪽 번호로 보여 준다.
                            if (field.InInstruction && IsPageField(field.Instruction)) current.Inlines.Add(new DocPageNumber(style, 0));
                            field.InInstruction = false;
                            field.SkipResult = false;
                        }
                        field.Depth = Math.Max(0, field.Depth - 1);
                        break;
                }
                continue;
            }
            if (child.Name.Namespace == W && name == "instrText")
            {
                if (field.Depth == 1 && field.InInstruction) field.Instruction += child.Value;
                continue;
            }
            if (field.InInstruction || field.SkipResult) continue;

            if (child.Name.Namespace == W)
            {
                switch (name)
                {
                    case "t":
                        current.Inlines.Add(new DocText(caps ? child.Value.ToUpperInvariant() : child.Value, style));
                        break;
                    case "tab":
                        current.Inlines.Add(new DocText("\t", style));
                        break;
                    case "noBreakHyphen":
                        current.Inlines.Add(new DocText("-", style));
                        break;
                    case "cr":
                        current.Inlines.Add(new DocLineBreak());
                        break;
                    case "br":
                        if (child.Attribute(W + "type")?.Value == "page")
                        {
                            // 쪽 나누기 뒤의 글은 새 쪽에서 시작하는 문단으로 떼어 낸다.
                            output.Add(current);
                            current = new DocParagraph(current.Style) { PageBreakBefore = true };
                        }
                        else current.Inlines.Add(new DocLineBreak());
                        break;
                    case "sym":
                        if (child.Attribute(W + "char")?.Value is { } code && int.TryParse(code, NumberStyles.HexNumber, null, out var value))
                            current.Inlines.Add(new DocText(BulletText(((char)(value < 0x100 ? value + 0xF000 : value)).ToString()), style));
                        break;
                    case "footnoteReference":
                    case "endnoteReference":
                        AddNote(child, name == "endnoteReference", style, current);
                        break;
                    case "footnoteRef":
                    case "endnoteRef":
                        if (_noteMark is not null) current.Inlines.Add(new DocText(_noteMark + " ", style with { Script = 1 }));
                        break;
                    case "drawing":
                        ReadDrawing(child, current, boxes);
                        break;
                    case "pict":
                    case "object":
                        ReadVml(child, current, boxes);
                        break;
                }
            }
            else if (child.Name == Mc + "AlternateContent")
            {
                foreach (var choice in Choose(child))
                {
                    if (choice.Name == W + "drawing") ReadDrawing(choice, current, boxes);
                    else if (choice.Name == W + "pict") ReadVml(choice, current, boxes);
                }
            }
        }
    }

    private void AddNote(XElement reference, bool endnote, CharStyle style, DocParagraph current)
    {
        var id = reference.Attribute(W + "id")?.Value ?? "";
        var number = endnote ? ++_endnoteCount : ++_footnoteCount;
        // Word의 기본 번호 모양: 각주는 1, 2, 3, 미주는 i, ii, iii.
        var mark = endnote ? Numberer.Format(number, 3) : number.ToString(CultureInfo.InvariantCulture);
        current.Inlines.Add(new DocText(mark, style with { Script = 1 }));
        if (!(endnote ? _endnotes : _footnotes).TryGetValue(id, out var note)) return;

        var previous = (_part, _noteMark);
        _part = endnote ? "word/endnotes.xml" : "word/footnotes.xml";
        _noteMark = mark;
        try
        {
            var blocks = ReadBlocks(note.Elements());
            (endnote ? _endnoteBlocks : _section!.Footnotes).AddRange(blocks);
        }
        finally
        {
            (_part, _noteMark) = previous;
        }
    }

    private void ReadDrawing(XElement drawing, DocParagraph current, List<DocBlock> boxes)
    {
        foreach (var frame in drawing.Elements().Where(e => e.Name == Wp + "inline" || e.Name == Wp + "anchor"))
        {
            var extent = frame.Element(Wp + "extent");
            var width = Units.FromEmu(Double(extent?.Attribute("cx")) ?? 0);
            var height = Units.FromEmu(Double(extent?.Attribute("cy")) ?? 0);
            var blips = frame.Descendants(A + "blip").ToList();
            if (blips.Count > 0)
            {
                var part = Target(_part, blips[0].Attribute(R + "embed")?.Value);
                current.Inlines.Add(new DocImage(part is null ? null : LoadBytes(part), width, height));
            }
            foreach (var textbox in frame.Descendants(W + "txbxContent")) AddTextBox(textbox, boxes);
        }
    }

    private void ReadVml(XElement pict, DocParagraph current, List<DocBlock> boxes)
    {
        foreach (var shape in pict.Descendants().Where(e => e.Name.Namespace == V && e.Element(V + "imagedata") is not null))
        {
            var (width, height) = VmlSize(shape.Attribute("style")?.Value);
            var part = Target(_part, shape.Element(V + "imagedata")!.Attribute(R + "id")?.Value);
            current.Inlines.Add(new DocImage(part is null ? null : LoadBytes(part), width, height));
        }
        foreach (var textbox in pict.Descendants(W + "txbxContent")) AddTextBox(textbox, boxes);
    }

    private void AddTextBox(XElement content, List<DocBlock> boxes)
    {
        var box = new DocBox();
        box.Blocks.AddRange(ReadBlocks(content.Elements()));
        if (box.Blocks.Count > 0) boxes.Add(box);
    }

    /// <summary>VML style의 width·height(pt, in, cm, mm, px)를 1/96인치로.</summary>
    private static (double Width, double Height) VmlSize(string? style)
    {
        double width = 0, height = 0;
        foreach (var part in (style ?? "").Split(';'))
        {
            var pair = part.Split(':', 2);
            if (pair.Length != 2) continue;
            var value = Length(pair[1].Trim());
            if (pair[0].Trim() == "width") width = value;
            else if (pair[0].Trim() == "height") height = value;
        }
        return (width, height);
    }

    private static double Length(string text)
    {
        var unit = new string(text.SkipWhile(c => char.IsDigit(c) || c is '.' or '-').ToArray());
        if (!double.TryParse(text[..^unit.Length], NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return 0;
        return unit switch
        {
            "pt" => number * 96 / 72,
            "in" => number * 96,
            "cm" => number * 96 / 2.54,
            "mm" => number * 96 / 25.4,
            _ => number,
        };
    }

    // 표: 셀 합치기와 테두리는 Word 규칙(gridSpan, vMerge, 표·셀 테두리, 표 스타일)을 따른다.
    private sealed class CellInfo
    {
        public int Column, Row, Span = 1, RowSpan = 1;
        public double Width, Height;
        public VerticalAlign VerticalAlign;
        public Thickness Padding;
        public XElement? Borders;
        public uint? Fill;
        public List<DocBlock> Blocks = [];
    }

    private DocTable ReadTable(XElement tbl)
    {
        var tblPr = tbl.Element(W + "tblPr");
        var styleId = tblPr?.Element(W + "tblStyle")?.Attribute(W + "val")?.Value ?? _defaultTableStyle;
        var styleChain = StyleChain(styleId).ToList();
        XElement? TableProperty(string name) =>
            tblPr?.Element(W + name) ?? styleChain.Select(s => s.Element(W + "tblPr")?.Element(W + name)).LastOrDefault(e => e is not null);

        var tableBorders = TableProperty("tblBorders");
        var margins = TableProperty("tblCellMar");
        var defaultPadding = new Thickness(
            Margin(margins, "left", "start") ?? 7.2, Margin(margins, "top", null) ?? 0,
            Margin(margins, "right", "end") ?? 7.2, Margin(margins, "bottom", null) ?? 0);

        var table = new DocTable();
        var grid = tbl.Element(W + "tblGrid")?.Elements(W + "gridCol").Select(c => Units.FromTwip(Double(c.Attribute(W + "w")) ?? 0)).ToList() ?? [];

        var cells = new List<CellInfo>();
        var open = new Dictionary<int, CellInfo>();
        var rowIndex = 0;
        foreach (var tr in Flatten(tbl.Elements()).Where(e => e.Name == W + "tr"))
        {
            var column = Int(tr.Element(W + "trPr")?.Element(W + "gridBefore")?.Attribute(W + "val")) ?? 0;
            var rowHeight = Double(tr.Element(W + "trPr")?.Element(W + "trHeight")?.Attribute(W + "val")) is { } h ? Units.FromTwip(h) : 0;
            foreach (var tc in Flatten(tr.Elements()).Where(e => e.Name == W + "tc"))
            {
                var tcPr = tc.Element(W + "tcPr");
                var span = Math.Max(1, Int(tcPr?.Element(W + "gridSpan")?.Attribute(W + "val")) ?? 1);
                var merge = tcPr?.Element(W + "vMerge");
                if (merge is not null && merge.Attribute(W + "val")?.Value != "restart" && open.TryGetValue(column, out var origin))
                {
                    origin.RowSpan++;
                    column += span;
                    continue;
                }
                var cellMargins = tcPr?.Element(W + "tcMar");
                var info = new CellInfo
                {
                    Column = column,
                    Row = rowIndex,
                    Span = span,
                    Height = rowHeight,
                    Width = column + span <= grid.Count ? grid.Skip(column).Take(span).Sum()
                        : Units.FromTwip(Double(tcPr?.Element(W + "tcW")?.Attribute(W + "w")) ?? 1440),
                    VerticalAlign = tcPr?.Element(W + "vAlign")?.Attribute(W + "val")?.Value switch
                    {
                        "center" => VerticalAlign.Center,
                        "bottom" => VerticalAlign.Bottom,
                        _ => VerticalAlign.Top,
                    },
                    Padding = new Thickness(
                        Margin(cellMargins, "left", "start") ?? defaultPadding.Left, Margin(cellMargins, "top", null) ?? defaultPadding.Top,
                        Margin(cellMargins, "right", "end") ?? defaultPadding.Right, Margin(cellMargins, "bottom", null) ?? defaultPadding.Bottom),
                    Borders = tcPr?.Element(W + "tcBorders"),
                    Fill = Color(tcPr?.Element(W + "shd")?.Attribute(W + "fill")?.Value),
                    Blocks = ReadBlocks(tc.Elements()),
                };
                cells.Add(info);
                for (var c = column; c < column + span; c++) open.Remove(c);
                if (merge is not null) open[column] = info;
                column += span;
            }
            rowIndex++;
        }

        var columns = Math.Max(grid.Count, cells.Count == 0 ? 1 : cells.Max(c => c.Column + c.Span));
        if (grid.Count >= columns) table.ColumnWidths.AddRange(grid.Take(columns).Select(w => Math.Max(4, w)));
        else
        {
            var docCells = cells.Select(c => new DocCell { Column = c.Column, ColumnSpan = c.Span, Width = c.Width }).ToList();
            table.ColumnWidths.AddRange(Units.ColumnWidths(columns, docCells));
        }

        for (var r = 0; r < rowIndex; r++)
        {
            var row = new List<DocCell>();
            foreach (var info in cells.Where(c => c.Row == r).OrderBy(c => c.Column))
            {
                var lastColumn = info.Column + info.Span >= columns;
                var lastRow = info.Row + info.RowSpan >= rowIndex;
                var border = new BorderFill(
                    Line(info.Borders, tableBorders, "left", "start", info.Column == 0 ? "left" : "insideV"),
                    Line(info.Borders, tableBorders, "right", "end", lastColumn ? "right" : "insideV"),
                    Line(info.Borders, tableBorders, "top", null, info.Row == 0 ? "top" : "insideH"),
                    Line(info.Borders, tableBorders, "bottom", null, lastRow ? "bottom" : "insideH"),
                    info.Fill);
                var cell = new DocCell
                {
                    Column = info.Column,
                    Row = info.Row,
                    ColumnSpan = info.Span,
                    RowSpan = info.RowSpan,
                    Width = table.ColumnWidths.Skip(info.Column).Take(info.Span).Sum(),
                    Height = info.Height,
                    VerticalAlign = info.VerticalAlign,
                    Padding = info.Padding,
                    Border = border,
                };
                cell.Blocks.AddRange(info.Blocks);
                row.Add(cell);
            }
            table.Rows.Add(row);
        }
        return table;
    }

    private static double? Margin(XElement? margins, string name, string? alias)
    {
        var element = margins?.Element(W + name) ?? (alias is null ? null : margins?.Element(W + alias));
        return Double(element?.Attribute(W + "w")) is { } twips ? Units.FromTwip(twips) : null;
    }

    /// <summary>
    /// 셀 테두리에 그 변이 적혀 있으면 그것을, 없으면 표 테두리에서 그 자리에 맞는 선(바깥선 또는 안쪽 선)을 쓴다.
    /// </summary>
    private static BorderLine Line(XElement? cellBorders, XElement? tableBorders, string side, string? alias, string tableSide)
    {
        var tableAlias = tableSide switch { "left" => "start", "right" => "end", _ => null };
        var element = cellBorders?.Element(W + side) ?? (alias is null ? null : cellBorders?.Element(W + alias))
                      ?? tableBorders?.Element(W + tableSide) ?? (tableAlias is null ? null : tableBorders?.Element(W + tableAlias));
        if (element is null) return BorderLine.None;
        var kind = element.Attribute(W + "val")?.Value;
        if (kind is null or "nil" or "none") return BorderLine.None;
        // sz는 1/8pt 단위다. 아주 가는 선도 보이도록 최소 0.75로 둔다.
        var width = Math.Max(0.75, (Double(element.Attribute(W + "sz")) ?? 4) / 8 * 96 / 72);
        return new BorderLine(width, Color(element.Attribute(W + "color")?.Value) ?? 0xFF000000);
    }

    private static bool On(XElement element)
    {
        var value = element.Attribute(W + "val")?.Value;
        return value is null or "1" or "true" or "on";
    }

    private static bool On(XAttribute attribute) => attribute.Value is "1" or "true" or "on";

    private static int? Int(XAttribute? attribute) =>
        int.TryParse(attribute?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static double? Double(XAttribute? attribute) =>
        double.TryParse(attribute?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static uint? Color(string? hex) =>
        hex is { Length: 6 } && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb) ? 0xFF000000 | rgb : null;
}
