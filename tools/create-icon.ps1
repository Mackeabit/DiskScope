# Regenerate the original DiskScope vector mark as a multi-resolution Windows ICO.
# Windows / PowerShell; uses the installed System.Drawing implementation, no download.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$assets = Join-Path (Split-Path $PSScriptRoot -Parent) 'src/DiskScope.App/Assets'
New-Item -ItemType Directory -Path $assets -Force | Out-Null
$sizes = @(16, 20, 24, 32, 40, 48, 64, 96, 128, 256)
$images = [Collections.Generic.List[byte[]]]::new()
foreach ($size in $sizes) {
    $bitmap = [Drawing.Bitmap]::new($size, $size, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    $graphics.Clear([Drawing.Color]::Transparent)
    $graphics.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $graphics.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $graphics.ScaleTransform($size / 256.0, $size / 256.0)
    function Fill-Rounded([string]$hex, [single]$x, [single]$y, [single]$width, [single]$height, [single]$radius) {
        $shape = [Drawing.Drawing2D.GraphicsPath]::new()
        $diameter = 2 * $radius
        $shape.AddArc($x, $y, $diameter, $diameter, 180, 90)
        $shape.AddArc($x + $width - $diameter, $y, $diameter, $diameter, 270, 90)
        $shape.AddArc($x + $width - $diameter, $y + $height - $diameter, $diameter, $diameter, 0, 90)
        $shape.AddArc($x, $y + $height - $diameter, $diameter, $diameter, 90, 90)
        $shape.CloseFigure()
        $brush = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml($hex))
        try { $graphics.FillPath($brush, $shape) } finally { $brush.Dispose(); $shape.Dispose() }
    }
    try {
        Fill-Rounded '#122B3D' 8 8 240 240 50
        Fill-Rounded '#29B6B0' 30 30 105 196 16
        Fill-Rounded '#568EE8' 147 30 79 91 16
        Fill-Rounded '#F0B557' 147 133 79 93 16
        $outline = [Drawing.Pen]::new([Drawing.ColorTranslator]::FromHtml('#122B3D'), 26)
        $white = [Drawing.Pen]::new([Drawing.Color]::White, 15)
        foreach ($pen in @($outline, $white)) {
            $pen.StartCap = $pen.EndCap = [Drawing.Drawing2D.LineCap]::Round
            $graphics.DrawLine($pen, 153, 150, 205, 202)
            $graphics.DrawEllipse($pen, 68, 61, 98, 98)
        }
        $outline.Dispose(); $white.Dispose()
        $stream = [IO.MemoryStream]::new()
        try { $bitmap.Save($stream, [Drawing.Imaging.ImageFormat]::Png); $images.Add($stream.ToArray()) }
        finally { $stream.Dispose() }
        if ($size -eq 256) { $bitmap.Save((Join-Path $assets 'DiskScope.png'), [Drawing.Imaging.ImageFormat]::Png) }
    } finally { $graphics.Dispose(); $bitmap.Dispose() }
}
$icon = [IO.File]::Create((Join-Path $assets 'DiskScope.ico'))
$writer = [IO.BinaryWriter]::new($icon)
try {
    $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
    [uint32]$offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        [byte]$edge = if ($sizes[$i] -eq 256) { 0 } else { $sizes[$i] }
        $writer.Write($edge); $writer.Write($edge); $writer.Write([byte]0); $writer.Write([byte]0)
        $writer.Write([uint16]1); $writer.Write([uint16]32)
        $writer.Write([uint32]$images[$i].Length); $writer.Write($offset)
        $offset += $images[$i].Length
    }
    foreach ($bytes in $images) { $writer.Write($bytes) }
} finally { $writer.Dispose(); $icon.Dispose() }
Write-Output "Created DiskScope.ico (16–256 px) and DiskScope.png in $assets"
