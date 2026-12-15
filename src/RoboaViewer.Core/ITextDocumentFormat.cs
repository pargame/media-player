namespace RoboaViewer.Core;

/// <summary>
/// 글자로만 된 문서(텍스트, 마크다운)를 고쳐 저장할 수 있는 형식. 문서를 그려 주는 플러그인이 이것도 구현하면 앱이 고치기 화면을 연다.
/// </summary>
public interface ITextDocumentFormat : IPlugin
{
    /// <summary>파일의 글을 통째로 읽는다. 백그라운드 스레드에서 불린다.</summary>
    TextDocument ReadText(string path);

    /// <summary>고친 글을 쓴다. 읽을 때의 인코딩과 줄 끝 모양을 지킨다.</summary>
    void WriteText(TextDocument document, string path);
}

/// <summary>고칠 글과, 다시 쓸 때 형식이 쓰려고 붙여 둔 것(인코딩, 줄 끝 모양). Format은 앱이 들여다보지 않고 그대로 돌려준다.</summary>
public sealed record TextDocument(string Text, object? Format = null);
