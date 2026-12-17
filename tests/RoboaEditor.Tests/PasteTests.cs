using RoboaEditor.App;

namespace RoboaEditor.Tests;

// 엑셀에서 복사한 칸을 붙여 넣어 표로 열 때 쓰는 CSV.
public static class PasteTests
{
    public static void CopiedCellsBecomeCsv()
    {
        var rows = TableText.ParseClipboard("이름\t값\r\n가,나\t\"따옴표 \"\"안\"\"\"\r\n줄\n바꿈\t2\r\n");
        Check.Equal("이름,값\r\n\"가,나\",\"따옴표 \"\"안\"\"\"\r\n줄\r\n바꿈,2\r\n", PastedFiles.ToCsv(rows));
    }
}
