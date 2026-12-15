using System.IO;

namespace MediaPlayer.Core;

/// <summary>파일을 쓰다가 실패해도 원래 파일이 깨지지 않게 쓴다.</summary>
public static class AtomicFile
{
    /// <summary>옆에 임시 파일을 먼저 쓰고, 다 쓴 뒤에 path로 바꿔 끼운다.</summary>
    public static void Write(string path, Action<Stream> write)
    {
        var temp = path + ".saving";
        try
        {
            using (var stream = File.Create(temp)) write(stream);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
