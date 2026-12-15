using System.IO;

namespace RoboaEditor.Core;

/// <summary>
/// 다른 프로그램이 열어 둔 파일도 읽는다. 엑셀·Word는 고칠 수 있게 파일을 열어 두는데, File.OpenRead와 File.ReadAllBytes는
/// 쓰기로 열려 있는 파일을 거절하므로 그런 파일은 "다른 프로세스에서 사용 중"이라며 열리지 않는다.
/// </summary>
public static class SharedFile
{
    public static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public static byte[] ReadAllBytes(string path)
    {
        using var stream = OpenRead(path);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
