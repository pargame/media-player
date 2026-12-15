using RoboaViewer.App;

namespace RoboaViewer.Tests;

public static class FileAssociationsTests
{
    private const string Self = @"C:\Users\someone\Downloads\Viewer.exe";
    private const string Installed = @"C:\Users\someone\AppData\Local\Programs\Viewer\Viewer.exe";

    public static void 받은_실행_파일은_등록이_없거나_끊겼을_때만_스스로_등록한다()
    {
        // 등록이 없으면 등록한다.
        Check.True(FileAssociations.NeedsRegistration(null, false, Self, null, "1.11.0"));
        // 등록된 실행 파일이 사라졌으면(받은 파일을 옮기거나 지웠다) 지금 파일로 다시 등록한다.
        Check.True(FileAssociations.NeedsRegistration(@"C:\old\Viewer.exe", false, Self, "1.11.0", "1.11.0"));
        // 다른 자리의 앱(설치본)이 맡고 있으면 건드리지 않는다.
        Check.True(!FileAssociations.NeedsRegistration(Installed, true, Self, "1.0.0", "1.11.0"));
        // 이 파일이 맡고 있으면 버전이 바뀌었을 때만 다시 등록한다. 대소문자만 다른 경로는 같은 파일이다.
        Check.True(!FileAssociations.NeedsRegistration(Self.ToUpperInvariant(), true, Self, "1.11.0", "1.11.0"));
        Check.True(FileAssociations.NeedsRegistration(Self, true, Self, "1.10.1", "1.11.0"));
        Check.True(FileAssociations.NeedsRegistration(Self, true, Self, null, "1.11.0"));
    }

    public static void 열기_명령에서_실행_파일_경로를_꺼낸다()
    {
        Check.Equal(@"C:\Program Files\App\app.exe", FileAssociations.ExeOf("\"C:\\Program Files\\App\\app.exe\" \"%1\""));
        Check.Equal(@"C:\App\app.exe", FileAssociations.ExeOf(@"C:\App\app.exe %1"));
        Check.True(FileAssociations.ExeOf(null) is null);
        Check.True(FileAssociations.ExeOf("  ") is null);
    }
}
