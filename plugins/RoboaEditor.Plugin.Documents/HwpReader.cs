using RoboaEditor.Core;
using System.IO;
using System.Text;
using System.Windows;

namespace RoboaEditor.Plugin.Documents;

/// <summary>
/// HWP 5.0 바이너리 문서를 공통 모델로 읽는다. 글자·문단 모양, 문단 번호·글머리표, 표, 그림, 글상자의 글,
/// 머리말·꼬리말, 쪽 번호, 각주·미주를 읽고 수식·도형 모양은 건너뛴다.
/// </summary>
internal sealed class HwpReader
{
    private readonly CompoundFile _file;
    private readonly bool _compressed;
    private readonly List<string>[] _faces = new List<string>[7];
    private readonly List<CharStyle> _charStyles = [];
    private readonly List<ParaStyle> _paraStyles = [];
    private readonly List<BorderFill> _borderFills = [];
    private readonly List<(string Stream, bool? Compressed)> _binData = [];
    private readonly List<NumberingDef> _numberings = [];
    private readonly List<string> _bullets = [];
    private readonly Numberer _numberer = new();
    private readonly List<DocBlock> _endnotes = [];
    private DocSection _section = new(PageSetup.Default);
    private NumberingDef? _outline;
    private int _footnoteCount;
    private int _endnoteCount;

    // 각주·미주 본문을 읽는 동안의 번호. 그 안의 자동 번호가 이 번호로 바뀐다.
    private int? _noteNumber;

    // 문단 글자 속 확장 컨트롤(8글자 차지, CTRL_HEADER와 짝)과 인라인 컨트롤(8글자 차지, 짝 없음).
    private static readonly HashSet<int> ExtendedControls = [1, 2, 3, 11, 12, 14, 15, 16, 17, 18, 21, 22, 23];
    private static readonly HashSet<int> InlineControls = [4, 5, 6, 7, 8, 9, 19, 20];

    private static readonly double[] BorderWidthsMm = [0.1, 0.12, 0.15, 0.2, 0.25, 0.3, 0.4, 0.5, 0.6, 0.7, 1.0, 1.5, 2.0, 3.0, 4.0, 5.0];

    private HwpReader(CompoundFile file)
    {
        _file = file;
        var header = file.Read("FileHeader");
        if (header.Length < 40 || !Encoding.ASCII.GetString(header, 0, 17).StartsWith("HWP Document File", StringComparison.Ordinal))
            throw new InvalidDataException("한글 문서 파일이 아니에요");
        var props = BitConverter.ToUInt32(header, 36);
        if ((props & 2) != 0) throw new InvalidOperationException("암호가 걸린 한글 문서는 열 수 없어요");
        if ((props & 4) != 0) throw new InvalidOperationException("배포용 한글 문서는 열 수 없어요");
        _compressed = (props & 1) != 0;
        for (var i = 0; i < _faces.Length; i++) _faces[i] = [];
    }

    public static List<DocSection> Read(string path)
    {
        var reader = new HwpReader(new CompoundFile(SharedFile.ReadAllBytes(path)));
        reader.ReadDocInfo();
        return reader.ReadSections();
    }

    private byte[] Stream(string path) => _compressed ? RecordReader.Inflate(_file.Read(path)) : _file.Read(path);

    private void ReadDocInfo()
    {
        var records = RecordReader.Read(Stream("DocInfo"));
        int[] faceCounts = [];
        var faceIndex = 0;
        foreach (var r in records)
        {
            switch (r.Tag)
            {
                case Tags.IdMappings:
                    faceCounts = Enumerable.Range(1, 7).Select(i => r.I32(i * 4)).ToArray();
                    break;
                case Tags.BinData:
                    _binData.Add(ReadBinData(r));
                    break;
                case Tags.FaceName:
                    // 언어(한글, 영문, 한자, 일어, 기타, 기호, 사용자) 순서로 개수만큼 이어서 나온다.
                    var lang = 0;
                    for (int sum = 0; lang < faceCounts.Length && faceIndex >= sum + faceCounts[lang]; lang++) sum += faceCounts[lang];
                    if (lang < 7) _faces[lang].Add(Encoding.Unicode.GetString(r.Data, 3, Math.Min(r.U16(1) * 2, r.Data.Length - 3)));
                    faceIndex++;
                    break;
                case Tags.BorderFill:
                    _borderFills.Add(ReadBorderFill(r));
                    break;
                case Tags.CharShape:
                    _charStyles.Add(ReadCharShape(r));
                    break;
                case Tags.ParaShape:
                    _paraStyles.Add(ReadParaShape(r));
                    break;
                case Tags.Numbering:
                    _numberings.Add(ReadNumbering(r));
                    break;
                case Tags.Bullet:
                    // 문단 머리 정보(12바이트) 다음이 글머리표 글자다.
                    _bullets.Add(Numberer.Bullet(r.Data.Length >= 14 ? (char)r.U16(12) : '\0'));
                    break;
            }
        }
    }

    private static (string, bool?) ReadBinData(HwpRecord r)
    {
        var props = r.U16(0);
        bool? compressed = ((props >> 4) & 3) switch { 1 => true, 2 => false, _ => null };
        if ((props & 0xF) == 0) return ("", compressed); // 외부 파일 연결은 읽지 않는다.
        var id = r.U16(2);
        var extension = Encoding.Unicode.GetString(r.Data, 6, Math.Min(r.U16(4) * 2, r.Data.Length - 6));
        return ($"BinData/BIN{id:X4}.{extension}", compressed);
    }

    private CharStyle ReadCharShape(HwpRecord r)
    {
        var hangul = Face(0, r.U16(0));
        var latin = Face(1, r.U16(2));
        var relative = r.U8(28) is var rel and > 0 ? rel / 100.0 : 1;
        var props = r.U32(46);
        return new CharStyle(
            latin, hangul,
            Units.FromCentiPoint(r.I32(42)) * relative,
            Bold: (props & 2) != 0,
            Italic: (props & 1) != 0,
            Underline: ((props >> 2) & 3) == 1,
            Strike: ((props >> 18) & 7) != 0,
            Color: ToArgb(r.U32(52)),
            Script: (props & (1 << 15)) != 0 ? 1 : (props & (1 << 16)) != 0 ? -1 : 0);
    }

    /// <summary>수준 7개마다 문단 머리 정보(속성 4, 너비 보정 2, 본문과의 거리 2, 글자 모양 4)와 형식 문자열, 그 뒤에 시작 번호들.</summary>
    private static NumberingDef ReadNumbering(HwpRecord r)
    {
        var formats = new string[7];
        var shapes = new int[7];
        var starts = Enumerable.Repeat(1, 7).ToArray();
        var offset = 0;
        for (var level = 0; level < 7; level++)
        {
            if (offset + 14 > r.Data.Length)
            {
                formats[level] = $"^{level + 1}.";
                continue;
            }
            shapes[level] = (int)((r.U32(offset) >> 5) & 0xF);
            offset += 12;
            int length = r.U16(offset);
            offset += 2;
            length = Math.Min(length, (r.Data.Length - offset) / 2);
            formats[level] = Encoding.Unicode.GetString(r.Data, offset, length * 2);
            offset += length * 2;
        }
        offset += 2; // 예전 판의 공통 시작 번호
        for (var level = 0; level < 7 && offset + 4 <= r.Data.Length; level++, offset += 4)
            if (r.U32(offset) is var start and > 0 and < 10000) starts[level] = (int)start;
        return new NumberingDef(formats, shapes, starts);
    }

    private string Face(int lang, int index) => index < _faces[lang].Count ? _faces[lang][index] : "";

    // 문단 여백·들여쓰기·문단 간격은 HWPUNIT의 두 배로 저장돼 있다.
    private static ParaStyle ReadParaShape(HwpRecord r)
    {
        var props = r.U32(0);
        var align = ((props >> 2) & 7) switch
        {
            1 => TextAlign.Left,
            2 => TextAlign.Right,
            3 => TextAlign.Center,
            _ => TextAlign.Justify,
        };
        int kind;
        double value;
        if (r.Data.Length >= 54)
        {
            kind = (int)(r.U32(46) & 0x1F);
            value = r.I32(50);
        }
        else
        {
            kind = (int)(props & 3);
            value = r.I32(24);
        }
        var (lineKind, lineValue) = kind switch
        {
            1 => (LineSpacingKind.Fixed, Units.FromHwp(value / 2)),
            3 => (LineSpacingKind.Minimum, Units.FromHwp(value / 2)),
            0 => (LineSpacingKind.Percent, value <= 0 ? 160 : value),
            _ => (LineSpacingKind.Percent, 160.0),
        };
        // 속성 23~24비트가 문단 머리 종류, 25~27비트가 수준, 30바이트째가 번호·글머리표 ID(1부터)다.
        var head = (HeadKind)((props >> 23) & 3);
        return new ParaStyle(align,
            Units.FromHwp(r.I32(4) / 2.0), Units.FromHwp(r.I32(8) / 2.0), Units.FromHwp(r.I32(12) / 2.0),
            Units.FromHwp(r.I32(16) / 2.0), Units.FromHwp(r.I32(20) / 2.0), lineKind, lineValue,
            head, r.U16(30), (int)((props >> 25) & 7));
    }

    private static BorderFill ReadBorderFill(HwpRecord r)
    {
        // 속성(2) 다음에 왼쪽·오른쪽·위·아래 선이 종류(1)·굵기(1)·색(4) 순서로 6바이트씩 나온다.
        BorderLine Line(int side)
        {
            var offset = 2 + side * 6;
            return r.U8(offset) == 0
                ? BorderLine.None
                : new BorderLine(Units.FromMillimeter(BorderWidthsMm[Math.Min(r.U8(offset + 1), BorderWidthsMm.Length - 1)]), ToArgb(r.U32(offset + 2)));
        }
        uint? fill = null;
        const int fillOffset = 2 + 4 * 6 + 6;
        if ((r.U32(fillOffset) & 1) != 0)
        {
            var color = r.U32(fillOffset + 4);
            if (color != 0xFFFFFFFF) fill = ToArgb(color);
        }
        return new BorderFill(Line(0), Line(1), Line(2), Line(3), fill);
    }

    private BorderFill BorderFillAt(int id) => id >= 1 && id <= _borderFills.Count ? _borderFills[id - 1] : BorderFill.None;

    private static uint ToArgb(uint colorRef) =>
        0xFF000000 | (colorRef & 0xFF) << 16 | (colorRef & 0xFF00) | (colorRef >> 16) & 0xFF;

    private List<DocSection> ReadSections()
    {
        var sections = new List<DocSection>();
        for (var i = 0; _file.Exists($"BodyText/Section{i}"); i++)
        {
            var records = RecordReader.Read(Stream($"BodyText/Section{i}"));
            var section = new DocSection(PageSetup.Default);
            if (sections.Count > 0) section.Areas = [.. sections[^1].Areas];
            _section = section;
            var index = 0;
            var level = records.Count > 0 ? records[0].Level : 0;
            section.Blocks.AddRange(ReadParagraphs(records, ref index, level, int.MaxValue, section));
            if (section.Footnotes.Count > 0) section.Blocks.AddRange([new DocRule(), .. section.Footnotes]);
            sections.Add(section);
        }
        if (_endnotes.Count > 0 && sections.Count > 0) sections[^1].Blocks.AddRange([new DocRule(), .. _endnotes]);
        return sections;
    }

    /// <summary>index부터 같은 level의 문단을 count개(또는 끝까지) 읽는다.</summary>
    private List<DocBlock> ReadParagraphs(List<HwpRecord> records, ref int index, int level, int count, DocSection? section)
    {
        var blocks = new List<DocBlock>();
        for (var read = 0; read < count && index < records.Count; read++)
        {
            var r = records[index];
            if (r.Level != level || r.Tag != Tags.ParaHeader) break;
            var end = SubtreeEnd(records, index);
            blocks.AddRange(ReadParagraph(records, index, end, section));
            index = end;
        }
        return blocks;
    }

    private static int SubtreeEnd(List<HwpRecord> records, int index)
    {
        var level = records[index].Level;
        var end = index + 1;
        while (end < records.Count && records[end].Level > level) end++;
        return end;
    }

    private IEnumerable<DocBlock> ReadParagraph(List<HwpRecord> records, int start, int end, DocSection? section)
    {
        var header = records[start];
        var style = header.U16(8) < _paraStyles.Count ? _paraStyles[header.U16(8)] : ParaStyle.Default;
        var childLevel = header.Level + 1;

        var text = "";
        var shapes = new List<(int Pos, int Id)>();
        var controls = new List<(int Start, int End)>();
        for (var i = start + 1; i < end; i++)
        {
            var r = records[i];
            if (r.Level != childLevel) continue;
            switch (r.Tag)
            {
                case Tags.ParaText: text = Encoding.Unicode.GetString(r.Data); break;
                case Tags.ParaCharShape:
                    for (var p = 0; p + 8 <= r.Data.Length; p += 8) shapes.Add(((int)r.U32(p), (int)r.U32(p + 4)));
                    break;
                case Tags.CtrlHeader: controls.Add((i, SubtreeEnd(records, i))); break;
            }
        }
        if (shapes.Count == 0) shapes.Add((0, 0));

        var blocks = new List<DocBlock>();
        var paragraph = new DocParagraph(style) { PageBreakBefore = (header.U8(11) & 4) != 0 };
        var buffer = new StringBuilder();
        var shapeIndex = 0;
        var controlIndex = 0;

        CharStyle Current() => shapes[shapeIndex].Id < _charStyles.Count ? _charStyles[shapes[shapeIndex].Id] : CharStyle.Default;
        void Flush()
        {
            if (buffer.Length == 0) return;
            paragraph.Inlines.Add(new DocText(buffer.ToString(), Current()));
            buffer.Clear();
        }
        void FlushParagraph()
        {
            Flush();
            if (paragraph.Inlines.Count > 0) blocks.Add(paragraph);
            paragraph = new DocParagraph(style);
        }

        for (var i = 0; i < text.Length;)
        {
            while (shapeIndex + 1 < shapes.Count && shapes[shapeIndex + 1].Pos <= i)
            {
                Flush();
                shapeIndex++;
            }
            var c = text[i];
            if (c >= 32)
            {
                buffer.Append(c);
                i++;
                continue;
            }
            switch (c)
            {
                case (char)13:
                    i = text.Length;
                    break;
                case (char)10:
                    Flush();
                    paragraph.Inlines.Add(new DocLineBreak());
                    i++;
                    break;
                case (char)9:
                    buffer.Append('\t');
                    i += 8;
                    break;
                case (char)24:
                    buffer.Append('-');
                    i++;
                    break;
                case (char)30 or (char)31:
                    buffer.Append(' ');
                    i++;
                    break;
                default:
                    if (ExtendedControls.Contains(c))
                    {
                        if (controlIndex < controls.Count)
                        {
                            var (cs, ce) = controls[controlIndex++];
                            Flush();
                            foreach (var item in ReadControl(records, cs, ce, section, Current()))
                            {
                                if (item is DocInline inline) paragraph.Inlines.Add(inline);
                                else if (item is DocBlock block)
                                {
                                    FlushParagraph();
                                    blocks.Add(block);
                                }
                            }
                        }
                        i += 8;
                    }
                    else i += InlineControls.Contains(c) ? 8 : 1;
                    break;
            }
        }
        Flush();
        // 빈 문단도 한 줄을 차지하므로, 글자 모양을 알 수 있게 빈 글자를 넣어 둔다.
        if (paragraph.Inlines.Count == 0 && blocks.Count == 0) paragraph.Inlines.Add(new DocText("", Current()));
        if (paragraph.Inlines.Count > 0) blocks.Add(paragraph);
        if (blocks.Count > 0 && blocks[0] is DocParagraph first)
        {
            if ((header.U8(11) & 4) != 0) first.PageBreakBefore = true;
            // 구역 정의(개요 번호)가 첫 문단 안에 있으므로 번호는 문단을 다 읽은 뒤에 센다.
            if (HeadText(style) is { } headText)
            {
                var headStyle = first.Inlines.OfType<DocText>().FirstOrDefault()?.Style ?? Current();
                first.Inlines.Insert(0, new DocText(headText + " ", headStyle));
            }
        }
        return blocks;
    }

    /// <summary>문단 머리(개요 번호, 문단 번호, 글머리표) 글자. 번호는 읽는 순서대로 센다.</summary>
    private string? HeadText(ParaStyle style)
    {
        switch (style.Head)
        {
            case HeadKind.Outline when _outline is not null:
                return _numberer.Next(_outline, style.HeadLevel);
            case HeadKind.Number when style.HeadId >= 1 && style.HeadId <= _numberings.Count:
                return _numberer.Next(_numberings[style.HeadId - 1], style.HeadLevel);
            case HeadKind.Bullet when style.HeadId >= 1 && style.HeadId <= _bullets.Count:
                return _bullets[style.HeadId - 1];
            default:
                return null;
        }
    }

    private static string ControlId(HwpRecord r)
    {
        var id = r.U32(0);
        return new string([(char)(id >> 24), (char)((id >> 16) & 0xFF), (char)((id >> 8) & 0xFF), (char)(id & 0xFF)]);
    }

    /// <summary>
    /// 컨트롤 하나를 읽어 글 속에 들어갈 그림·글자나 문단 사이에 들어갈 표·글상자로 돌려준다.
    /// 머리말·꼬리말·쪽 번호·각주는 지금 구역에 모아 둔다. style은 컨트롤 자리의 글자 모양이다.
    /// </summary>
    private IEnumerable<object> ReadControl(List<HwpRecord> records, int start, int end, DocSection? section, CharStyle style)
    {
        var header = records[start];
        switch (ControlId(header))
        {
            case "secd":
                if (section is not null)
                {
                    for (var i = start + 1; i < end; i++)
                        if (records[i].Tag == Tags.PageDef) section.Page = ReadPageDef(records[i]);
                }
                // 18바이트째가 개요 번호로 쓸 번호 정의 ID(1부터)다.
                if (header.U16(18) is var outline and >= 1 && outline <= _numberings.Count) _outline = _numberings[outline - 1];
                break;
            case "head" or "foot":
            {
                // 속성 0~1비트: 0 양쪽, 1 짝수 쪽, 2 홀수 쪽.
                var parity = (header.U32(4) & 3) switch { 1 => PageParity.Even, 2 => PageParity.Odd, _ => PageParity.Both };
                var area = new DocArea(ControlId(header) == "head", parity);
                area.Blocks.AddRange(ReadList(records, start, end));
                _section.Areas.RemoveAll(a => a.IsHeader == area.IsHeader && a.Parity == parity);
                _section.Areas.Add(area);
                break;
            }
            case "pgnp":
            {
                // 속성 0~7비트 번호 모양, 8~11비트 위치. 그 뒤로 사용자 기호, 앞 장식, 뒤 장식, 줄표 글자.
                var props = header.U32(4);
                var side = header.Data.Length >= 16 && header.U16(14) is var dash and > 0 ? ((char)dash).ToString() : "";
                var position = (int)((props >> 8) & 0xF);
                _section.PageNumber = new PageNumberSetup(
                    position <= (int)PageNumberPosition.InsideBottom ? (PageNumberPosition)position : PageNumberPosition.BottomCenter,
                    (int)(props & 0xFF), side);
                break;
            }
            case "atno":
            {
                // 속성 0~3비트: 0 쪽, 1 각주, 2 미주. 4~11비트 번호 모양. 번호(2), 사용자 기호, 앞 장식, 뒤 장식이 뒤따른다.
                var props = header.U32(4);
                var shape = (int)((props >> 4) & 0xFF);
                if ((props & 0xF) == 0)
                {
                    yield return new DocPageNumber(style, shape);
                    break;
                }
                if ((props & 0xF) is 1 or 2 && _noteNumber is { } note)
                {
                    yield return new DocText(Decoration(header, 12) + Numberer.Format(note, shape) + Decoration(header, 14), style);
                }
                break;
            }
            case "fn  " or "en  ":
            {
                var endnote = ControlId(header) == "en  ";
                var number = endnote ? ++_endnoteCount : ++_footnoteCount;
                var outer = _noteNumber;
                _noteNumber = number;
                var blocks = ReadList(records, start, end);
                _noteNumber = outer;
                (endnote ? _endnotes : _section.Footnotes).AddRange(blocks);
                // 번호(4) 다음에 앞 장식, 뒤 장식, 번호 모양이 온다.
                var mark = Decoration(header, 8) + Numberer.Format(number, header.Data.Length >= 14 ? header.U16(12) : 0) + Decoration(header, 10);
                yield return new DocText(mark, style with { Script = 1 });
                break;
            }
            case "cold":
                // 속성 2~9비트가 단 수, 그 다음 두 바이트가 단 사이 간격이다.
                if (section is { Columns: 0 })
                {
                    section.Columns = Math.Max(1, (header.U16(4) >> 2) & 0xFF);
                    section.ColumnGap = Units.FromHwp(header.U16(6));
                }
                break;
            case "tbl ":
            {
                yield return DocFloat.Place(Placement(header), ReadTable(records, start, end));
                break;
            }
            case "gso ":
            {
                var placement = Placement(header);
                foreach (var item in ReadShape(records, start, end)) yield return DocFloat.Place(placement, item);
                break;
            }
        }
    }

    /// <summary>
    /// 표·그리기 개체 컨트롤 머리의 개체 공통 속성. 글자처럼 다루는 개체면 null이다.
    /// 속성(4) 다음에 세로 오프셋(4), 가로 오프셋(4), 너비(4), 높이(4)가 온다.
    /// </summary>
    private static ObjectPlacement? Placement(HwpRecord header)
    {
        var props = header.U32(4);
        if ((props & 1) != 0) return null;
        // 3~4비트 세로 기준(종이, 쪽, 문단), 5~7비트 세로 맞춤, 8~9비트 가로 기준(종이, 쪽, 단, 문단), 10~12비트 가로 맞춤,
        // 21~23비트 글과의 배치(어울림, 자리 차지, 글 뒤로, 글 앞으로).
        var vertical = ((props >> 3) & 3) switch { 0 => ObjectBase.Paper, 1 => ObjectBase.Page, _ => ObjectBase.Paragraph };
        var horizontal = ((props >> 8) & 3) switch { 0 => ObjectBase.Paper, 1 => ObjectBase.Page, 2 => ObjectBase.Column, _ => ObjectBase.Paragraph };
        var wrap = ((props >> 21) & 7) switch
        {
            1 => ObjectWrap.TopAndBottom,
            2 => ObjectWrap.BehindText,
            3 => ObjectWrap.InFrontOfText,
            _ => ObjectWrap.Square,
        };
        return new ObjectPlacement(
            vertical, Align((props >> 5) & 7), Units.FromHwp(header.I32(8)),
            horizontal, Align((props >> 10) & 7), Units.FromHwp(header.I32(12)),
            Units.FromHwp(header.U32(16)), Units.FromHwp(header.U32(20)), wrap);

        // 0 위·왼쪽, 1 가운데, 2 아래·오른쪽, 3 안쪽, 4 바깥쪽. 안쪽·바깥쪽은 홀짝 쪽을 가리지 않고 위·왼쪽과 아래·오른쪽으로 본다.
        static ObjectAlign Align(uint value) => value switch { 1 => ObjectAlign.Center, 2 or 4 => ObjectAlign.End, _ => ObjectAlign.Start };
    }

    private static string Decoration(HwpRecord r, int offset) =>
        r.Data.Length >= offset + 2 && r.U16(offset) is var c and > 0 ? ((char)c).ToString() : "";

    /// <summary>컨트롤 바로 아래의 문단 목록(LIST_HEADER와 그 뒤 문단들)을 읽는다.</summary>
    private List<DocBlock> ReadList(List<HwpRecord> records, int start, int end)
    {
        var level = records[start].Level + 1;
        for (var i = start + 1; i < end; i++)
        {
            if (records[i].Level != level || records[i].Tag != Tags.ListHeader) continue;
            var count = records[i].I16(0);
            i++;
            return ReadParagraphs(records, ref i, level, count, null);
        }
        return [];
    }

    private static PageSetup ReadPageDef(HwpRecord r)
    {
        double width = Units.FromHwp(r.U32(0)), height = Units.FromHwp(r.U32(4));
        if ((r.U32(36) & 1) != 0) (width, height) = (height, width);
        double left = Units.FromHwp(r.U32(8)), right = Units.FromHwp(r.U32(12));
        double top = Units.FromHwp(r.U32(16)), bottom = Units.FromHwp(r.U32(20));
        double headerSpace = Units.FromHwp(r.U32(24)), footerSpace = Units.FromHwp(r.U32(28)), gutter = Units.FromHwp(r.U32(32));
        return new PageSetup(width, height, new Thickness(left + gutter, top + headerSpace, right, bottom + footerSpace), top, bottom);
    }

    private DocTable ReadTable(List<HwpRecord> records, int start, int end)
    {
        var table = new DocTable();
        var columns = 0;
        var cells = new List<DocCell>();
        var level = records[start].Level + 1;
        var seenTable = false;
        for (var i = start + 1; i < end;)
        {
            var r = records[i];
            if (r.Level != level) { i++; continue; }
            if (r.Tag == Tags.Table)
            {
                columns = r.U16(6);
                seenTable = true;
                i++;
            }
            else if (r.Tag == Tags.ListHeader)
            {
                var count = r.I16(0);
                i++;
                if (!seenTable)
                {
                    // 표 레코드보다 앞에 오는 문단 목록은 캡션이다.
                    table.Caption.AddRange(ReadParagraphs(records, ref i, level, count, null));
                    continue;
                }
                var cell = new DocCell
                {
                    Column = r.U16(8),
                    Row = r.U16(10),
                    ColumnSpan = Math.Max(1, (int)r.U16(12)),
                    RowSpan = Math.Max(1, (int)r.U16(14)),
                    Width = Units.FromHwp(r.U32(16)),
                    Height = Units.FromHwp(r.U32(20)),
                    VerticalAlign = ((r.U32(4) >> 21) & 3) switch { 1 => VerticalAlign.Center, 2 => VerticalAlign.Bottom, _ => VerticalAlign.Top },
                    Padding = new Thickness(Units.FromHwp(r.U16(24)), Units.FromHwp(r.U16(28)), Units.FromHwp(r.U16(26)), Units.FromHwp(r.U16(30))),
                    Border = BorderFillAt(r.U16(32)),
                };
                cell.Blocks.AddRange(ReadParagraphs(records, ref i, level, count, null));
                cells.Add(cell);
            }
            else i++;
        }

        columns = Math.Max(columns, cells.Count == 0 ? 0 : cells.Max(c => c.Column + c.ColumnSpan));
        table.ColumnWidths.AddRange(Units.ColumnWidths(columns, cells));
        foreach (var row in cells.GroupBy(c => c.Row).OrderBy(g => g.Key))
            table.Rows.Add(row.OrderBy(c => c.Column).ToList());
        return table;
    }

    /// <summary>그리기 개체. 그림은 글 속 그림으로, 글이 든 도형은 글상자로 돌려준다.</summary>
    private IEnumerable<object> ReadShape(List<HwpRecord> records, int start, int end)
    {
        var header = records[start];
        var width = Units.FromHwp(header.U32(16));
        var height = Units.FromHwp(header.U32(20));
        for (var i = start + 1; i < end;)
        {
            var r = records[i];
            if (r.Tag == Tags.ShapePicture)
            {
                yield return new DocImage(ReadBin(r.U16(71)), width, height);
                i++;
            }
            else if (r.Tag == Tags.ListHeader)
            {
                var count = r.I16(0);
                var level = r.Level;
                i++;
                var box = new DocBox();
                box.Blocks.AddRange(ReadParagraphs(records, ref i, level, count, null));
                if (box.Blocks.Count > 0) yield return box;
            }
            else i++;
        }
    }

    private byte[]? ReadBin(int id)
    {
        if (id < 1 || id > _binData.Count || _binData[id - 1].Stream is not { Length: > 0 } stream || !_file.Exists(stream)) return null;
        var data = _file.Read(stream);
        if (!(_binData[id - 1].Compressed ?? _compressed)) return data;
        try
        {
            return RecordReader.Inflate(data);
        }
        catch (InvalidDataException)
        {
            return data;
        }
    }
}
