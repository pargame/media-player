using System.Windows.Documents;
using System.Windows.Markup;
using RoboaEditor.Plugin.Documents;

namespace RoboaEditor.Tests;

// 마크다운을 고칠 때 미리보기는 바뀐 블록만 고치되, 결과는 처음부터 다시 만든 것과 같아야 한다.
public static class MarkdownPreviewTests
{
    private const string Original = "# 제목\n\n첫 문단 **굵게**.\n\n- 하나\n- 둘\n\n| 가 | 나 |\n|---|---|\n| 1 | 2 |\n\n```\n코드\n```\n\n끝 문단.\n";

    /// <summary>문서를 XAML로 적은 것과 블록 모양 목록(Tag). 둘 다 같아야 같은 미리보기다.</summary>
    private static string Shape(FlowDocument document)
    {
        var keys = document.Tag as List<string>;
        document.Tag = null;
        var xaml = XamlWriter.Save(document);
        document.Tag = keys;
        return xaml + "\n" + string.Join("\n", keys ?? []);
    }

    private static void Same(string before, string after)
    {
        var renderer = new MarkdownRenderer();
        var updated = renderer.UpdatePreview(renderer.BuildPreview(before, ""), after, "");
        var fresh = renderer.BuildPreview(after, "");
        Check.Equal(Shape(fresh), Shape(updated));
    }

    public static void UpdatedPreviewMatchesRebuilt() => UiThread.Run(() =>
    {
        Same(Original, Original.Replace("첫 문단", "고친 첫 문단"));
        Same(Original, Original.Replace("첫 문단", "## 첫 문단"));
        Same(Original, "앞에 넣은 문단\n\n" + Original);
        Same(Original, Original + "\n뒤에 붙인 문단\n");
        Same(Original, Original.Replace("- 하나\n- 둘\n\n", ""));
        Same(Original, Original.Replace("| 1 | 2 |", "| 1 | 2 |\n| 3 | 4 |"));
        Same(Original, "");
        Same("", Original);
    });

    public static void UnchangedTextKeepsTheSameDocument() => UiThread.Run(() =>
    {
        var renderer = new MarkdownRenderer();
        var shown = renderer.BuildPreview(Original, "");
        Check.True(ReferenceEquals(shown, renderer.UpdatePreview(shown, Original.Replace("끝", "마지막"), "")));
    });
}
