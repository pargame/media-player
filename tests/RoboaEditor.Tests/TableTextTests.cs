using RoboaEditor.App;

namespace RoboaEditor.Tests;

public static class TableTextTests
{
    public static void 클립보드_글은_탭과_줄바꿈으로_나누고_따옴표로_감싼_칸을_푼다()
    {
        Check.Rows([["a", "b"], ["c", ""]], TableText.ParseClipboard("a\tb\r\nc\t\r\n"));
        Check.Rows([["줄\n바꿈", "따\"옴표"], ["x"]], TableText.ParseClipboard("\"줄\n바꿈\"\t\"따\"\"옴표\"\nx"));
        // 따옴표로 시작해도 칸이 따옴표로 끝나지 않으면 그냥 글자다.
        Check.Rows([["\"가\"나", "b"]], TableText.ParseClipboard("\"가\"나\tb"));
        Check.Rows([[""], ["a"]], TableText.ParseClipboard("\na"));
        Check.Equal(0, TableText.ParseClipboard("").Count);
    }

    public static void 클립보드_글로_만든_것을_다시_읽으면_같은_칸이_된다()
    {
        string[][] cells = [["a", "탭\t든 칸", "\"따옴표\""], ["여러\r\n줄", "", "1,200"]];
        Check.Rows(cells, TableText.ParseClipboard(TableText.FormatClipboard(cells)));
    }

    public static void 숫자로_읽히는_글자만_숫자로_본다()
    {
        (string Text, double? Number)[] cases =
        [
            ("1,200", 1200), ("-3.5", -3.5), ("25%", 0.25), ("₩1,000", 1000), (" 7 ", 7), ("(5)", -5),
            ("", null), ("가", null), ("2026-12-01", null), ("010-1234-5678", null), ("NaN", null), ("Infinity", null), ("1.2.3", null),
        ];
        foreach (var (text, number) in cases)
            Check.Equal(number, TableText.TryParseNumber(text, out var value) ? value : null, text);
    }
}
