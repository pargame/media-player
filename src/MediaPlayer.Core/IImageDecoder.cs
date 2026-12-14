using System.Windows.Media;

namespace MediaPlayer.Core;

/// <summary>사진 디코더. 앱이 백그라운드 스레드에서 호출하므로 Freeze된 이미지를 돌려줘야 한다.</summary>
public interface IImageDecoder : IPlugin
{
    ImageSource Decode(string path);
}
