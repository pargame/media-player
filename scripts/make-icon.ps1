# 앱 아이콘(app.ico)을 그려서 만든다. 로보아 심볼(r과 점) 아래 빈 자리에 재생 세모를 넣은 모양이다.
# 심볼 모양은 사내 브랜드 원본(roboa-symbol.svg)의 경로를 그대로 옮긴 것이므로, 로고가 바뀌면 아래 경로를 함께 고친다.
# 크기마다 벡터로 새로 그려서 작은 크기에서도 흐려지지 않는다. -Preview를 주면 크기별 모습을 한 장에 모은 PNG도 만든다.
param(
    [string]$Out = (Join-Path $PSScriptRoot '..\src\RoboaEditor.App\app.ico'),
    [string]$Preview,
    [string]$Background = '#141D3D',
    [string]$Letter = '#FFFFFF',
    [string]$Dot = '#344DA0',
    [string]$Play = '#4CC2FF'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase

# 심볼 원본 좌표(가로 167.22, 세로 175.57).
$letterPath = 'M91.88,1.78L70.52,1.81C31.6,1.81 0.03,33.38 0.03,72.3L0,156.55C0,167.07 8.59,175.57 19.11,175.57C29.63,175.57 38.13,167.06 38.13,156.54L38.1,97.63L38.36,77.33C38.52,74.03 39.1,70.75 40.04,67.58L40.12,67.41C42.31,61.11 45.89,55.42 50.62,50.73C56.48,45.23 63.94,41.77 71.93,40.85C76.52,40.24 81.13,39.96 85.76,40L90.51,39.89C90.96,39.88 91.44,39.85 91.89,39.85C102.41,39.85 110.94,31.32 110.94,20.8C110.94,10.28 102.4,1.78 91.88,1.78Z'
$dotCenter = New-Object Windows.Point 146.37, 20.85
$dotRadius = 20.85
# 재생 세모: r의 기둥 오른쪽, 팔 아래 빈 자리. 모서리는 같은 색 굵은 선으로 둥글린다.
$playPath = 'M80,84L80,166L150,125Z'
$playRound = 16
# 세모까지 넣은 전체 그림의 크기(둥글린 만큼 밖으로 나간다).
$artWidth = 167.22
$artHeight = 175.57

function New-Brush([string]$hex) {
    $brush = New-Object Windows.Media.SolidColorBrush ([Windows.Media.ColorConverter]::ConvertFromString($hex))
    $brush.Freeze()
    $brush
}

function New-IconImage([int]$size) {
    $visual = New-Object Windows.Media.DrawingVisual
    $dc = $visual.RenderOpen()

    # 바탕: 가장자리를 조금 띄운 둥근 네모.
    $inset = $size * 0.035
    $side = $size - 2 * $inset
    $radius = $side * 0.225
    $dc.DrawRoundedRectangle((New-Brush $Background), $null, (New-Object Windows.Rect $inset, $inset, $side, $side), $radius, $radius)

    # 그림을 바탕 가운데에 놓는다.
    $scale = $side * 0.68 / $artHeight
    $left = ($size - $artWidth * $scale) / 2
    $top = ($size - $artHeight * $scale) / 2
    $dc.PushTransform((New-Object Windows.Media.TranslateTransform $left, $top))
    $dc.PushTransform((New-Object Windows.Media.ScaleTransform $scale, $scale))

    $dc.DrawGeometry((New-Brush $Letter), $null, [Windows.Media.Geometry]::Parse($letterPath))
    $dc.DrawEllipse((New-Brush $Dot), $null, $dotCenter, $dotRadius, $dotRadius)
    $playBrush = New-Brush $Play
    $pen = New-Object Windows.Media.Pen $playBrush, $playRound
    $pen.LineJoin = 'Round'
    $dc.DrawGeometry($playBrush, $pen, [Windows.Media.Geometry]::Parse($playPath))

    $dc.Pop()
    $dc.Pop()
    $dc.Close()

    $bitmap = New-Object Windows.Media.Imaging.RenderTargetBitmap $size, $size, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $bitmap.Freeze()
    $bitmap
}

function ConvertTo-Png($bitmap) {
    $encoder = New-Object Windows.Media.Imaging.PngBitmapEncoder
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = New-Object IO.MemoryStream
    $encoder.Save($stream)
    , $stream.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 96, 128, 256
$images = @{}
foreach ($size in $sizes) { $images[$size] = New-IconImage $size }

# ICO: 머리 6바이트, 그림마다 목록 16바이트, 그 뒤에 PNG를 차례로 붙인다. 256은 크기 칸에 0으로 적는다.
$pngs = $sizes | ForEach-Object { , (ConvertTo-Png $images[$_]) }
$file = New-Object IO.MemoryStream
$writer = New-Object IO.BinaryWriter $file
$writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $edge = [byte]($sizes[$i] % 256)
    $writer.Write($edge); $writer.Write($edge); $writer.Write([byte]0); $writer.Write([byte]0)
    $writer.Write([uint16]1); $writer.Write([uint16]32)
    $writer.Write([uint32]$pngs[$i].Length); $writer.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($png in $pngs) { $writer.Write($png) }
$writer.Flush()
$Out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Out)
[IO.File]::WriteAllBytes($Out, $file.ToArray())
"Wrote $Out ($($sizes.Count) sizes)"

if ($Preview) {
    # 밝은 바탕과 어두운 바탕(작업 표시줄)에 크기별로 늘어놓는다. 작은 것은 눈으로 보려고 3배로도 한 번 더 그린다.
    $shown = 256, 64, 48, 32, 24, 16
    $visual = New-Object Windows.Media.DrawingVisual
    $dc = $visual.RenderOpen()
    $width = 760; $rowHeight = 300
    $dc.DrawRectangle((New-Brush '#F3F3F3'), $null, (New-Object Windows.Rect 0, 0, $width, $rowHeight))
    $dc.DrawRectangle((New-Brush '#202020'), $null, (New-Object Windows.Rect 0, $rowHeight, $width, $rowHeight))
    [Windows.Media.RenderOptions]::SetBitmapScalingMode($visual, 'NearestNeighbor')
    foreach ($row in 0, 1) {
        $x = 20; $y = $row * $rowHeight + 22
        foreach ($size in $shown) {
            $dc.DrawImage($images[$size], (New-Object Windows.Rect $x, $y, $size, $size))
            if ($size -le 32) { $dc.DrawImage($images[$size], (New-Object Windows.Rect $x, ($y + 150), ($size * 3), ($size * 3))) }
            $x += [Math]::Max($size, $(if ($size -le 32) { $size * 3 } else { 0 })) + 18
        }
    }
    $dc.Close()
    $sheet = New-Object Windows.Media.Imaging.RenderTargetBitmap $width, ($rowHeight * 2), 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
    $sheet.Render($visual)
    $Preview = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Preview)
    [IO.File]::WriteAllBytes($Preview, (ConvertTo-Png $sheet))
    "Wrote $Preview"
}
