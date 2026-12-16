[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing.Common
$assets = Join-Path (Split-Path -Parent $PSScriptRoot) 'src\Veltrix.UI\Assets'

function Color([string] $hex) { [Drawing.ColorTranslator]::FromHtml($hex) }

function Read-Png([int] $size) {
    $bitmap = [Drawing.Bitmap]::new($size, $size, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    $tile = [Drawing.Drawing2D.GraphicsPath]::new()
    $background = [Drawing.Drawing2D.LinearGradientBrush]::new([Drawing.Rectangle]::new(3,3,94,94), (Color '#332544'), (Color '#150F23'), 65)
    $edge = [Drawing.Pen]::new((Color '#7C6398'), 2)
    $left = [Drawing.Drawing2D.LinearGradientBrush]::new([Drawing.Rectangle]::new(20,26,36,53), (Color '#F5E8FF'), (Color '#A776E6'), 90)
    $right = [Drawing.Drawing2D.LinearGradientBrush]::new([Drawing.Rectangle]::new(41,26,39,53), (Color '#BE98F3'), (Color '#8260BD'), 90)
    $reflection = [Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(76,213,184,252))
    $buffer = [IO.MemoryStream]::new()
    try {
        $graphics.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $scale = [float]($size / 100.0)
        $graphics.ScaleTransform($scale, $scale)
        $tile.AddArc(3,3,42,42,180,90)
        $tile.AddArc(55,3,42,42,270,90)
        $tile.AddArc(55,55,42,42,0,90)
        $tile.AddArc(3,55,42,42,90,90)
        $tile.CloseFigure()
        $graphics.FillPath($background, $tile)
        $graphics.DrawPath($edge, $tile)
        $graphics.FillPolygon($left, [Drawing.Point[]]@([Drawing.Point]::new(20,26),[Drawing.Point]::new(38,26),[Drawing.Point]::new(56,69),[Drawing.Point]::new(47,79)))
        $graphics.FillPolygon($right, [Drawing.Point[]]@([Drawing.Point]::new(62,26),[Drawing.Point]::new(80,26),[Drawing.Point]::new(55,79),[Drawing.Point]::new(47,79),[Drawing.Point]::new(41,65)))
        $graphics.FillPolygon($reflection, [Drawing.Point[]]@([Drawing.Point]::new(41,65),[Drawing.Point]::new(47,79),[Drawing.Point]::new(55,79),[Drawing.Point]::new(59,70),[Drawing.Point]::new(51,58)))
        $bitmap.Save($buffer, [Drawing.Imaging.ImageFormat]::Png)
        return ,$buffer.ToArray()
    } finally {
        foreach ($item in $buffer,$reflection,$right,$left,$edge,$background,$tile,$graphics,$bitmap) { $item.Dispose() }
    }
}

foreach ($file in @{ 'Square44x44Logo.png' = 44; 'Square150x150Logo.png' = 150; 'StoreLogo.png' = 50 }.GetEnumerator()) {
    [IO.File]::WriteAllBytes((Join-Path $assets $file.Key), (Read-Png $file.Value))
}
$sizes = @(16, 24, 32, 48, 64, 128, 256)
$frames = foreach ($size in $sizes) { @{ Size = $size; Bytes = (Read-Png $size) } }
$file = [IO.File]::Create((Join-Path $assets 'Veltrix.ico'))
$writer = [IO.BinaryWriter]::new($file)
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$frames.Count)
    $offset = 6 + 16 * $frames.Count
    foreach ($frame in $frames) {
        $side = [byte]($frame.Size % 256)
        foreach ($value in $side,$side,0,0) { $writer.Write([byte]$value) }
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([uint32]$frame.Bytes.Length)
        $writer.Write([uint32]$offset)
        $offset += $frame.Bytes.Length
    }
    foreach ($frame in $frames) { $writer.Write([byte[]]$frame.Bytes) }
} finally { $writer.Dispose() }