# Draws the app icon (a thermometer with the widget's heat gradient) and writes a multi-size .ico (PNG entries).
param([string]$Out)
Add-Type -AssemblyName System.Drawing

function New-IconPng([int]$size) {
    $bmp = New-Object Drawing.Bitmap $size, $size, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.Clear([Drawing.Color]::Transparent)
    $s = $size / 64.0
    # rounded dark tile
    $tile = New-Object Drawing.Drawing2D.GraphicsPath
    $r = 14 * $s; $w = 60 * $s; $o = 2 * $s
    $tile.AddArc($o, $o, $r, $r, 180, 90); $tile.AddArc($o + $w - $r, $o, $r, $r, 270, 90)
    $tile.AddArc($o + $w - $r, $o + $w - $r, $r, $r, 0, 90); $tile.AddArc($o, $o + $w - $r, $r, $r, 90, 90); $tile.CloseFigure()
    $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 32, 34, 40))), $tile)
    # thermometer outline (stem + bulb)
    $white = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 240, 240, 240))
    $g.FillEllipse($white, 21 * $s, 38 * $s, 22 * $s, 22 * $s)
    $g.FillRectangle($white, 26 * $s, 8 * $s, 12 * $s, 36 * $s)
    $g.FillEllipse($white, 26 * $s, 3 * $s, 12 * $s, 12 * $s)
    # heat gradient fill: green (cool, top) -> amber -> red (hot, bulb)
    $rect = New-Object Drawing.RectangleF (24 * $s), (12 * $s), (16 * $s), (46 * $s)
    $grad = New-Object Drawing.Drawing2D.LinearGradientBrush $rect, ([Drawing.Color]::FromArgb(255, 46, 204, 113)), ([Drawing.Color]::FromArgb(255, 231, 76, 60)), 90
    $blend = New-Object Drawing.Drawing2D.ColorBlend 3
    $blend.Colors = @([Drawing.Color]::FromArgb(255, 46, 204, 113), [Drawing.Color]::FromArgb(255, 243, 156, 18), [Drawing.Color]::FromArgb(255, 231, 76, 60))
    $blend.Positions = @(0.0, 0.5, 1.0)
    $grad.InterpolationColors = $blend
    $g.FillEllipse($grad, 25 * $s, 42 * $s, 14 * $s, 14 * $s)
    $g.FillRectangle($grad, 29.5 * $s, 14 * $s, 5 * $s, 32 * $s)
    $g.Dispose()
    $ms = New-Object IO.MemoryStream
    $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    , $ms.ToArray()
}

$sizes = 16, 24, 32, 48, 256
$pngs = foreach ($z in $sizes) { , (New-IconPng $z) }
$fs = [IO.File]::Create($Out); $bw = New-Object IO.BinaryWriter $fs
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)      # ICONDIR
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {                                        # ICONDIRENTRY x n
    $z = $sizes[$i]; $len = $pngs[$i].Length
    $bw.Write([byte]($(if ($z -ge 256) { 0 } else { $z }))); $bw.Write([byte]($(if ($z -ge 256) { 0 } else { $z })))
    $bw.Write([byte]0); $bw.Write([byte]0); $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$len); $bw.Write([uint32]$offset); $offset += $len
}
foreach ($p in $pngs) { $bw.Write($p) }
$bw.Dispose(); $fs.Dispose()
