# Generates the PNG app icons Android needs to install the PWA (192, 512, maskable 512).
# Run once after changing the design; the PNGs are committed under public/icons.
# Usage: powershell -File scripts/generate-icons.ps1
Add-Type -AssemblyName System.Drawing
$out = Join-Path $PSScriptRoot '..\public\icons'
New-Item -ItemType Directory -Force $out | Out-Null

function New-Icon([int]$size, [string]$file, [double]$inset) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $bg = [System.Drawing.Color]::FromArgb(15, 17, 21)
    $fg = [System.Drawing.Color]::FromArgb(230, 232, 238)
    $green = [System.Drawing.Color]::FromArgb(63, 185, 80)
    $g.Clear($bg)
    # Content area shrinks for the maskable icon so Android's mask never clips it.
    $s = $size * (1 - 2 * $inset) / 512.0
    $o = $size * $inset
    $pen = New-Object System.Drawing.Pen $fg, ([float](24 * $s))
    $g.DrawRectangle($pen, [float]($o + 96 * $s), [float]($o + 128 * $s), [float](320 * $s), [float](208 * $s))
    $brush = New-Object System.Drawing.SolidBrush $fg
    $g.FillRectangle($brush, [float]($o + 216 * $s), [float]($o + 352 * $s), [float](80 * $s), [float](24 * $s))
    $g.FillRectangle($brush, [float]($o + 176 * $s), [float]($o + 384 * $s), [float](160 * $s), [float](20 * $s))
    $gb = New-Object System.Drawing.SolidBrush $green
    $g.FillEllipse($gb, [float]($o + 292 * $s), [float]($o + 236 * $s), [float](128 * $s), [float](128 * $s))
    $plus = New-Object System.Drawing.Pen $bg, ([float](16 * $s))
    $plus.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $plus.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $g.DrawLine($plus, [float]($o + 332 * $s), [float]($o + 300 * $s), [float]($o + 380 * $s), [float]($o + 300 * $s))
    $g.DrawLine($plus, [float]($o + 356 * $s), [float]($o + 276 * $s), [float]($o + 356 * $s), [float]($o + 324 * $s))
    $g.Dispose()
    $bmp.Save((Join-Path $out $file), [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}

New-Icon 192 'icon-192.png' 0
New-Icon 512 'icon-512.png' 0
New-Icon 512 'icon-maskable-512.png' 0.1
Write-Host "Icons written to $out"
