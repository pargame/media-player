using System.Windows.Media.Imaging;

namespace RoboaEditor.Core;

/// <summary>움직이는 사진의 한 장면. Image는 앞 장면들과 합성을 마친 전체 화면이다.</summary>
public sealed record AnimationFrame(BitmapSource Image, TimeSpan Delay);

/// <summary>움직이는 사진(GIF 등)도 열 수 있는 사진 디코더.</summary>
public interface IAnimatedImageDecoder : IImageDecoder
{
    /// <summary>
    /// 움직이는 사진이면 합성된 장면 목록을, 한 장짜리면 null을 돌려준다.
    /// 백그라운드 스레드에서 불리므로 장면마다 Freeze해서 돌려줘야 한다.
    /// </summary>
    IReadOnlyList<AnimationFrame>? DecodeAnimation(string path);
}
