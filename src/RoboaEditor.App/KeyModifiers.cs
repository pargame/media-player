using System.Windows.Input;

namespace RoboaEditor.App;

/// <summary>
/// 지금 눌린 조합 키(Ctrl·Shift·Alt). 실제 키보드에 AI 연동이 보낸 키의 조합 키를 더한 것이라, 키 처리에서는 Keyboard.Modifiers 대신
/// 이것을 읽는다. 그래야 AI가 보낸 Ctrl+Z 같은 키도 사람이 누른 것과 같은 길을 탄다. UI 스레드에서만 쓴다.
/// </summary>
internal static class KeyModifiers
{
    private static ModifierKeys _held;

    public static ModifierKeys Current => Keyboard.Modifiers | _held;

    /// <summary>돌려준 것을 Dispose할 때까지 keys를 눌린 것으로 본다.</summary>
    public static IDisposable Hold(ModifierKeys keys)
    {
        var before = _held;
        _held |= keys;
        return new Release(before);
    }

    private sealed class Release(ModifierKeys before) : IDisposable
    {
        public void Dispose() => _held = before;
    }
}
