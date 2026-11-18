# Draws BrowsePocket's tile and icon images (Dawn rose, a white pocket with a shield) into
# src/BrowsePocket.App/Assets. Run from the repository root:  powershell -File tools/make-icons.ps1
Add-Type -AssemblyName System.Drawing
$out = Join-Path $PSScriptRoot "..\src\BrowsePocket.App\Assets"
New-Item -ItemType Directory -Force $out | Out-Null
$rose = [System.Drawing.Color]::FromArgb(255, 0x9C, 0x3A, 0x66)

function New-RoundedPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 2 * $r
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

# The mark: a white pocket (rounded bottom, flat top) with a rose shield cut into it.
function Draw-Mark($g, [float]$cx, [float]$cy, [float]$size) {
    $white = [System.Drawing.Brushes]::White
    $w = $size; $h = $size * 0.92
    $x = $cx - $w / 2; $y = $cy - $h / 2
    $pocket = New-Object System.Drawing.Drawing2D.GraphicsPath
    $r = $w * 0.42
    $pocket.AddLine($x, $y, $x + $w, $y)
    $pocket.AddLine($x + $w, $y, $x + $w, $y + $h - $r)
    $pocket.AddArc($x + $w - 2 * $r, $y + $h - 2 * $r, 2 * $r, 2 * $r, 0, 90)
    $pocket.AddArc($x, $y + $h - 2 * $r, 2 * $r, 2 * $r, 90, 90)
    $pocket.CloseFigure()
    $g.FillPath($white, $pocket)
    $sw = $w * 0.42; $sh = $w * 0.5
    $sx = $cx - $sw / 2; $sy = $y + $h * 0.2
    $shield = New-Object System.Drawing.Drawing2D.GraphicsPath
    $shield.AddLine($sx, $sy, $cx, $sy - $sh * 0.12)
    $shield.AddLine($cx, $sy - $sh * 0.12, $sx + $sw, $sy)
    $shield.AddBezier($sx + $sw, $sy, $sx + $sw, $sy + $sh * 0.6, $cx + $sw * 0.2, $sy + $sh * 0.9, $cx, $sy + $sh)
    $shield.AddBezier($cx, $sy + $sh, $cx - $sw * 0.2, $sy + $sh * 0.9, $sx, $sy + $sh * 0.6, $sx, $sy)
    $shield.CloseFigure()
    $g.FillPath((New-Object System.Drawing.SolidBrush $rose), $shield)
}

function Save-Image([int]$w, [int]$h, [string]$name, [bool]$tile) {
    $bmp = New-Object System.Drawing.Bitmap $w, $h
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)
    $short = [Math]::Min($w, $h)
    if ($tile) {
        $g.FillRectangle((New-Object System.Drawing.SolidBrush $rose), 0, 0, $w, $h)
    } else {
        $g.FillPath((New-Object System.Drawing.SolidBrush $rose), (New-RoundedPath 0 0 $w $h ($short * 0.22)))
    }
    Draw-Mark $g ($w / 2) ($h / 2) ($short * 0.5)
    $bmp.Save((Join-Path $out $name), [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
}

Save-Image 44 44 "Square44x44Logo.png" $false
Save-Image 88 88 "Square44x44Logo.scale-200.png" $false
Save-Image 150 150 "Square150x150Logo.png" $true
Save-Image 300 300 "Square150x150Logo.scale-200.png" $true
Save-Image 310 150 "Wide310x150Logo.png" $true
Save-Image 50 50 "StoreLogo.png" $false
Save-Image 620 300 "SplashScreen.png" $true

# A multi-size .ico for the window and the unpackaged .exe.
$sizes = 16, 24, 32, 48, 64, 256
$pngs = foreach ($s in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.FillPath((New-Object System.Drawing.SolidBrush $rose), (New-RoundedPath 0 0 $s $s ($s * 0.22)))
    Draw-Mark $g ($s / 2) ($s / 2) ($s * 0.56)
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    ,$ms.ToArray()
}
$ico = New-Object System.IO.MemoryStream
$wr = New-Object System.IO.BinaryWriter $ico
$wr.Write([uint16]0); $wr.Write([uint16]1); $wr.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]
    $wr.Write([byte]($(if ($s -ge 256) { 0 } else { $s }))); $wr.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $wr.Write([byte]0); $wr.Write([byte]0); $wr.Write([uint16]1); $wr.Write([uint16]32)
    $wr.Write([uint32]$pngs[$i].Length); $wr.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $wr.Write($p) }
[System.IO.File]::WriteAllBytes((Join-Path $out "BrowsePocket.ico"), $ico.ToArray())
"Icons written to $out"
