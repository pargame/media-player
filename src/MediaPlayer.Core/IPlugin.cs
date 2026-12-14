namespace MediaPlayer.Core;

/// <summary>
/// 플러그인 공통 정보. 앱은 plugins 폴더의 DLL에서 이 인터페이스를 구현한 공개 클래스를 찾아
/// 매개변수 없는 생성자로 만든다.
/// </summary>
public interface IPlugin
{
    /// <summary>사용자에게 보여 줄 이름.</summary>
    string Name { get; }

    /// <summary>처리할 수 있는 확장자 목록. 점을 포함한 소문자로 적는다(예: ".mp4").</summary>
    IReadOnlyCollection<string> Extensions { get; }
}
