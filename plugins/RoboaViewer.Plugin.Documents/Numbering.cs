namespace RoboaViewer.Plugin.Documents;

/// <summary>문단 머리: 없음, 개요 번호, 문단 번호, 글머리표.</summary>
internal enum HeadKind { None, Outline, Number, Bullet }

/// <summary>
/// 번호 정의 하나. 수준(0~6)마다 "^1.^2." 같은 형식 문자열, 번호 모양, 시작 번호가 있다.
/// 형식 문자열의 ^n은 n수준의 현재 번호로 바뀐다.
/// </summary>
internal sealed record NumberingDef(string[] Formats, int[] Shapes, int[] Starts);

/// <summary>번호 정의마다 수준별 현재 번호를 세어 문단 머리 글자를 만든다.</summary>
internal sealed class Numberer
{
    private readonly Dictionary<NumberingDef, int?[]> _counters = [];

    public string Next(NumberingDef def, int level)
    {
        level = Math.Clamp(level, 0, def.Formats.Length - 1);
        if (!_counters.TryGetValue(def, out var counters)) _counters[def] = counters = new int?[def.Formats.Length];
        counters[level] = counters[level] is { } current ? current + 1 : def.Starts[level];
        for (var i = level + 1; i < counters.Length; i++) counters[i] = null;

        var format = def.Formats[level];
        var result = new System.Text.StringBuilder();
        for (var i = 0; i < format.Length; i++)
        {
            if (format[i] == '^' && i + 1 < format.Length && format[i + 1] is >= '1' and <= '9' && format[i + 1] - '1' < counters.Length)
            {
                var k = format[i + 1] - '1';
                result.Append(Format(counters[k] ?? def.Starts[k], def.Shapes[k]));
                i++;
            }
            else result.Append(format[i]);
        }
        return result.ToString();
    }

    private const string HangulSyllables = "가나다라마바사아자차카타파하";
    private const string HangulJamo = "ㄱㄴㄷㄹㅁㅂㅅㅇㅈㅊㅋㅌㅍㅎ";
    private const string HangulPhonetic = "일이삼사오육칠팔구십";
    private const string Ideographs = "一二三四五六七八九十";
    private const string Gapeul = "갑을병정무기경신임계";

    /// <summary>번호 모양 코드(HWP 문단 머리 정보의 순서)에 맞춰 숫자를 글자로 바꾼다. 범위를 넘으면 아라비아 숫자로 쓴다.</summary>
    public static string Format(int n, int shape)
    {
        if (n < 1) return n.ToString();
        string? Pick(string set) => n <= set.Length ? set[n - 1].ToString() : null;
        string? Range(int first, int count) => n <= count ? char.ConvertFromUtf32(first + n - 1) : null;
        return shape switch
        {
            1 => Range(0x2460, 20),
            2 => Roman(n),
            3 => Roman(n).ToLowerInvariant(),
            4 => Range('A', 26),
            5 => Range('a', 26),
            6 => Range(0x24B6, 26),
            7 => Range(0x24D0, 26),
            8 => Pick(HangulSyllables),
            9 => Range(0x326E, 14),
            10 => Pick(HangulJamo),
            11 => Range(0x3260, 14),
            12 => Pick(HangulPhonetic),
            13 => Pick(Ideographs),
            14 => Range(0x3280, 10),
            15 => Pick(Gapeul),
            16 => Pick("甲乙丙丁戊己庚辛壬癸"),
            _ => null,
        } ?? n.ToString();
    }

    /// <summary>HWPX의 번호 모양 이름을 HWP 코드로.</summary>
    public static int ShapeFromName(string? name) => name switch
    {
        "CIRCLED_DIGIT" => 1,
        "ROMAN_CAPITAL" => 2,
        "ROMAN_SMALL" => 3,
        "LATIN_CAPITAL" => 4,
        "LATIN_SMALL" => 5,
        "CIRCLED_LATIN_CAPITAL" => 6,
        "CIRCLED_LATIN_SMALL" => 7,
        "HANGUL_SYLLABLE" => 8,
        "CIRCLED_HANGUL_SYLLABLE" => 9,
        "HANGUL_JAMO" => 10,
        "CIRCLED_HANGUL_JAMO" => 11,
        "HANGUL_PHONETIC" => 12,
        "IDEOGRAPH" => 13,
        "CIRCLED_IDEOGRAPH" => 14,
        "DECAGON_CIRCLE" => 15,
        "DECAGON_CIRCLE_HANJA" => 16,
        _ => 0,
    };

    private static string Roman(int n)
    {
        if (n > 3999) return n.ToString();
        (int Value, string Text)[] table =
            [(1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"), (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I")];
        var result = new System.Text.StringBuilder();
        foreach (var (value, text) in table)
            for (; n >= value; n -= value) result.Append(text);
        return result.ToString();
    }

    /// <summary>
    /// 글머리표 글자. 한글은 Wingdings 같은 기호 글꼴의 사용자 영역(U+F0xx) 글자를 쓰는 일이 많아서
    /// 흔한 것은 유니코드 기호로 바꾸고, 모르는 것은 •로 그린다.
    /// </summary>
    public static string Bullet(char c)
    {
        if (c is < '' or > '') return c == '\0' ? "•" : c.ToString();
        return (c & 0xFF) switch
        {
            0x6C => "●",
            0x6E => "■",
            0x6F or 0x71 => "□",
            0x75 or 0x77 => "◆",
            0x76 => "❖",
            0xA7 => "▪",
            0xA1 => "○",
            0xD8 => "➢",
            0xE8 => "➔",
            0xFC => "✓",
            0xFE => "☑",
            _ => "•",
        };
    }
}

/// <summary>쪽 번호 위치. HWP 코드와 HWPX 이름 모두 이 순서를 따른다.</summary>
internal enum PageNumberPosition
{
    None, TopLeft, TopCenter, TopRight, BottomLeft, BottomCenter, BottomRight, OutsideTop, OutsideBottom, InsideTop, InsideBottom,
}

/// <summary>쪽 번호 넣기 설정. Side는 번호 양옆에 붙는 줄표 같은 글자다.</summary>
internal sealed record PageNumberSetup(PageNumberPosition Position, int Shape, string Side)
{
    public string Text(int page) => Side.Length > 0
        ? $"{Side} {Numberer.Format(page, Shape)} {Side}"
        : Numberer.Format(page, Shape);
}
