# Renders the Halcyon app icon (glossy orb, sine-wave line, green hill) to an .ico and a 512px PNG.
# Usage (needs STA for WPF):  powershell -STA -File design\make-icon.ps1 -OutIco src\Halcyon.App\Assets\halcyon.ico -OutPng design\icon-512.png
param([string]$OutIco, [string]$OutPng)
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase

function Render-Orb([int]$size) {
    $dv = New-Object System.Windows.Media.DrawingVisual
    $dc = $dv.RenderOpen()
    $s = [double]$size
    $c = New-Object System.Windows.Point ($s/2), ($s/2)
    $r = $s * 0.46

    # Body: deep-to-bright aqua radial gradient
    $body = New-Object System.Windows.Media.RadialGradientBrush
    $body.GradientOrigin = New-Object System.Windows.Point 0.5, 0.9
    $body.Center = New-Object System.Windows.Point 0.5, 0.72
    $body.RadiusX = 0.8; $body.RadiusY = 0.8
    $body.GradientStops.Add((New-Object System.Windows.Media.GradientStop ([System.Windows.Media.Color]::FromRgb(0x9B,0xF6,0xFF)), 0))
    $body.GradientStops.Add((New-Object System.Windows.Media.GradientStop ([System.Windows.Media.Color]::FromRgb(0x2A,0xA4,0xE8)), 0.5))
    $body.GradientStops.Add((New-Object System.Windows.Media.GradientStop ([System.Windows.Media.Color]::FromRgb(0x0B,0x4F,0xB0)), 1))
    $edge = New-Object System.Windows.Media.Pen ((New-Object System.Windows.Media.SolidColorBrush ([System.Windows.Media.Color]::FromRgb(0x0A,0x3F,0x8C)))), ([Math]::Max(1, $s*0.02))
    $dc.DrawEllipse($body, $edge, $c, $r, $r)

    # Clip the inner art to the sphere
    $clip = New-Object System.Windows.Media.EllipseGeometry $c, ($r*0.97), ($r*0.97)
    $dc.PushClip($clip)

    # Green "hill" wave at the bottom
    $hill = New-Object System.Windows.Media.StreamGeometry
    $ctx = $hill.Open()
    $ctx.BeginFigure((New-Object System.Windows.Point 0, ($s*0.70)), $true, $true)
    $ctx.BezierTo((New-Object System.Windows.Point ($s*0.30), ($s*0.56)), (New-Object System.Windows.Point ($s*0.62), ($s*0.80)), (New-Object System.Windows.Point $s, ($s*0.62)), $true, $true)
    $ctx.LineTo((New-Object System.Windows.Point $s, $s), $true, $true)
    $ctx.LineTo((New-Object System.Windows.Point 0, $s), $true, $true)
    $ctx.Close()
    $green = New-Object System.Windows.Media.LinearGradientBrush ([System.Windows.Media.Color]::FromRgb(0xA6,0xF0,0x5A)), ([System.Windows.Media.Color]::FromRgb(0x2F,0x9E,0x3A)), 90
    $dc.DrawGeometry($green, $null, $hill)

    # White wave: the shared logo path (design/tokens.json logo.wave), on a 24-unit grid
    $wave = [System.Windows.Media.Geometry]::Parse('M 4,11 C 5.3,9.46 6.55,8 8,8 C 9.45,8 10.7,9.46 12,11 C 13.3,12.54 14.55,14 16,14 C 17.45,14 18.7,12.54 20,11').Clone()
    $wave.Transform = New-Object System.Windows.Media.ScaleTransform ($s/24), ($s/24)
    $wpen = New-Object System.Windows.Media.Pen ([System.Windows.Media.Brushes]::White), ([Math]::Max(1.2, $s*1.8/24))
    $wpen.StartLineCap = 'Round'; $wpen.EndLineCap = 'Round'
    $dc.DrawGeometry($null, $wpen, $wave)
    $dc.Pop()

    # Gloss highlight over the top half
    $gloss = New-Object System.Windows.Media.LinearGradientBrush
    $gloss.StartPoint = New-Object System.Windows.Point 0.5, 0
    $gloss.EndPoint = New-Object System.Windows.Point 0.5, 1
    $gloss.GradientStops.Add((New-Object System.Windows.Media.GradientStop ([System.Windows.Media.Color]::FromArgb(0xF0,0xFF,0xFF,0xFF)), 0))
    $gloss.GradientStops.Add((New-Object System.Windows.Media.GradientStop ([System.Windows.Media.Color]::FromArgb(0x10,0xFF,0xFF,0xFF)), 1))
    $dc.DrawEllipse($gloss, $null, (New-Object System.Windows.Point ($s/2), ($s*0.30)), ($r*0.72), ($r*0.46))
    $dc.Close()

    $bmp = New-Object System.Windows.Media.Imaging.RenderTargetBitmap $size, $size, 96, 96, ([System.Windows.Media.PixelFormats]::Pbgra32)
    $bmp.Render($dv)
    $enc = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
    $enc.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bmp))
    $ms = New-Object System.IO.MemoryStream
    $enc.Save($ms)
    return ,$ms.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$pngs = @{}
foreach ($sz in $sizes) { $pngs[$sz] = Render-Orb $sz }
[IO.File]::WriteAllBytes($OutPng, (Render-Orb 512))

# ICO container with PNG-compressed entries
$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $out
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
foreach ($sz in $sizes) {
    $b = if ($sz -ge 256) { 0 } else { $sz }
    $w.Write([byte]$b); $w.Write([byte]$b); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([UInt16]1); $w.Write([UInt16]32)
    $w.Write([UInt32]$pngs[$sz].Length); $w.Write([UInt32]$offset)
    $offset += $pngs[$sz].Length
}
foreach ($sz in $sizes) { $w.Write($pngs[$sz]) }
$w.Flush()
[IO.File]::WriteAllBytes($OutIco, $out.ToArray())
"wrote $OutIco ($($out.Length) bytes)"
