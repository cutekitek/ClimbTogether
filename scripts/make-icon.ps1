# Generates package/icon.png (256x256) with System.Drawing. No downloads.
# Usage: powershell -ExecutionPolicy Bypass -File scripts/make-icon.ps1
param([string]$Out = (Join-Path $PSScriptRoot "..\package\icon.png"))

Add-Type -AssemblyName System.Drawing

$size = 256
$bmp = New-Object System.Drawing.Bitmap $size, $size
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit

# Background: near-black with a faint vertical gradient (a shaft going up).
$rect = New-Object System.Drawing.Rectangle 0, 0, $size, $size
$bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 30, 30, 32)), ([System.Drawing.Color]::FromArgb(255, 8, 8, 9)), 90
$g.FillRectangle($bg, $rect)

# Handholds: a zig-zag column of small grey blocks.
$hold = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 90, 90, 88))
$holds = @(@(60, 210), @(110, 180), @(70, 150), @(130, 120), @(90, 90), @(150, 62), @(115, 34), @(175, 196), @(190, 140), @(200, 88))
foreach ($h in $holds) { $g.FillRectangle($hold, $h[0], $h[1], 18, 8) }

# Four climbers (max 4 players): coloured dots, highest one amber.
$colors = @(
    [System.Drawing.Color]::FromArgb(255, 255, 199, 64),
    [System.Drawing.Color]::FromArgb(255, 120, 200, 255),
    [System.Drawing.Color]::FromArgb(255, 130, 230, 130),
    [System.Drawing.Color]::FromArgb(255, 240, 110, 100))
$pos = @(@(150, 44), @(90, 100), @(186, 150), @(68, 188))
for ($i = 0; $i -lt 4; $i++) {
    $b = New-Object System.Drawing.SolidBrush $colors[$i]
    $g.FillEllipse($b, $pos[$i][0], $pos[$i][1], 22, 22)
    $b.Dispose()
}

# Death mass creeping up from the bottom.
$mass = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(220, 150, 20, 20))
$pts = @()
for ($x = 0; $x -le $size; $x += 16) { $pts += New-Object System.Drawing.Point $x, (232 + [int](6 * [Math]::Sin($x / 20.0))) }
$pts += New-Object System.Drawing.Point $size, $size
$pts += New-Object System.Drawing.Point 0, $size
$g.FillPolygon($mass, [System.Drawing.Point[]]$pts)

# Border + title.
$pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 200, 200, 190)), 4
$g.DrawRectangle($pen, 2, 2, $size - 5, $size - 5)
$font = New-Object System.Drawing.Font "Consolas", 22, ([System.Drawing.FontStyle]::Bold), ([System.Drawing.GraphicsUnit]::Pixel)
$shadow = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(200, 0, 0, 0))
$white = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 235, 235, 225))
$fmt = New-Object System.Drawing.StringFormat
$fmt.Alignment = [System.Drawing.StringAlignment]::Center
$titleRect = New-Object System.Drawing.RectangleF 0, 8, $size, 30
$shadowRect = New-Object System.Drawing.RectangleF 2, 10, $size, 30
$g.DrawString("CLIMBTOGETHER", $font, $shadow, $shadowRect, $fmt)
$g.DrawString("CLIMBTOGETHER", $font, $white, $titleRect, $fmt)

$outFull = [System.IO.Path]::GetFullPath($Out)
New-Item -ItemType Directory -Force -Path (Split-Path $outFull) | Out-Null
$bmp.Save($outFull, [System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose()
Write-Host "Wrote $outFull"
