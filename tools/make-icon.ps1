<#
.SYNOPSIS
  XR Net logosunu uretir: siyah zemin uzerine beyaz imza tarzi X.
.PARAMETER OutDir
  Cikti klasoru (logo.ico ve logo256.png yazilir).
.PARAMETER Style
  Kalem (varsayilan): fonta bagli olmayan, genis uclu kalemle elde cizilmis imza X'i.
  Font: -Font ile verilen yazi tipinden X.
.PARAMETER Font
  Style Font iken kullanilacak yazi tipi (varsayilan Segoe Script).
.PARAMETER Preview
  Sadece stilleri karsilastiran bir onizleme PNG'si uret.
#>
param(
    [Parameter(Mandatory = $true)][string]$OutDir,
    [ValidateSet('Kalem', 'Font')][string]$Style = 'Kalem',
    [string]$Font = 'Segoe Script',
    [switch]$Preview
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function New-RoundedBase([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $r = [Math]::Max(2, [int]($size * 0.22)); $d = $r * 2
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $p.AddArc(0, 0, $d, $d, 180, 90); $p.AddArc($size - $d - 1, 0, $d, $d, 270, 90)
    $p.AddArc($size - $d - 1, $size - $d - 1, $d, $d, 0, 90); $p.AddArc(0, $size - $d - 1, $d, $d, 90, 90)
    $p.CloseFigure()
    $g.FillPath([System.Drawing.Brushes]::Black, $p)
    $p.Dispose()
    return , @($bmp, $g)
}

# Kubik Bezier noktasi; $p = x0,y0, x1,y1, x2,y2, x3,y3
function Get-BezierPoint([double[]]$p, [double]$t) {
    $u = 1.0 - $t
    $a = $u * $u * $u; $b = 3 * $u * $u * $t; $c = 3 * $u * $t * $t; $d = $t * $t * $t
    return , @(($a * $p[0] + $b * $p[2] + $c * $p[4] + $d * $p[6]), ($a * $p[1] + $b * $p[3] + $c * $p[5] + $d * $p[7]))
}

# Kalinlik profili: uclar ince, orta tam (0..1). Not: [Math]::Min'e double ver, int overload'u secilmesin.
function Get-Taper([double]$t) { [Math]::Max(0.08, [Math]::Pow([Math]::Sin([Math]::PI * [Math]::Min(1.0, $t * 1.05)), 0.55)) }

# Genis uclu kalem: ucu $nibDeg acisinda sabit duran bir kalemin egri boyunca taradigi alan.
# Her adim bir dortgen; hepsi ayni yone cevrilip Winding ile tek seferde doldurulur (dikis cizgisi olmaz).
function Add-NibStroke($path, [double[]]$bez, [double]$nibDeg, [double]$nibLen) {
    $ang = $nibDeg * [Math]::PI / 180
    $cx = [Math]::Cos($ang); $cy = [Math]::Sin($ang)
    $steps = 120
    $prev = $null; $prevW = 0.0
    for ($i = 0; $i -le $steps; $i++) {
        $t = $i / [double]$steps
        $pt = Get-BezierPoint $bez $t
        $w = (Get-Taper $t) * $nibLen / 2
        if ($null -ne $prev) {
            $q = [System.Drawing.PointF[]]@(
                (New-Object System.Drawing.PointF ([float]($prev[0] + $cx * $prevW)), ([float]($prev[1] + $cy * $prevW))),
                (New-Object System.Drawing.PointF ([float]($pt[0] + $cx * $w)), ([float]($pt[1] + $cy * $w))),
                (New-Object System.Drawing.PointF ([float]($pt[0] - $cx * $w)), ([float]($pt[1] - $cy * $w))),
                (New-Object System.Drawing.PointF ([float]($prev[0] - $cx * $prevW)), ([float]($prev[1] - $cy * $prevW))))
            $area = 0.0
            for ($k = 0; $k -lt 4; $k++) { $a = $q[$k]; $b = $q[($k + 1) % 4]; $area += $a.X * $b.Y - $b.X * $a.Y }
            if ($area -lt 0) { [Array]::Reverse($q) }
            $path.AddPolygon($q)
        }
        $prev = $pt; $prevW = $w
    }
}

function New-PenLogoBitmap([int]$size) {
    $base = New-RoundedBase $size; $bmp = $base[0]; $g = $base[1]
    # Koordinatlar 0..100 kutusunda; y asagi. Kalem ucu sag-yukari (-40 derece): "\" kalin, "/" ince cikar.
    $strokes = @(
        @{ b = @(12, 16, 36, 6, 52, 66, 90, 88); w = 19 },     # ana inis "\" (ust ucta kivrik)
        @{ b = @(10, 90, 40, 70, 58, 30, 92, 10); w = 7 }      # ince cikis "/"
    )
    # Imza alti cizgisi: 24px ve alti boyutta okunurlugu bozdugu icin cizilmez
    if ($size -gt 24) { $strokes += @{ b = @(30, 98, 55, 93, 80, 95, 102, 86); w = 4.5 } }

    $fill = New-Object System.Drawing.Drawing2D.GraphicsPath ([System.Drawing.Drawing2D.FillMode]::Winding)
    $line = New-Object System.Drawing.Drawing2D.GraphicsPath
    foreach ($s in $strokes) {
        Add-NibStroke $fill ([double[]]$s.b) -40 $s.w
        $b = [float[]]$s.b
        $line.StartFigure(); $line.AddBezier($b[0], $b[1], $b[2], $b[3], $b[4], $b[5], $b[6], $b[7])
    }
    $bounds = $fill.GetBounds()
    $scale = $size * 0.72 / [Math]::Max($bounds.Width, $bounds.Height)
    $m = New-Object System.Drawing.Drawing2D.Matrix
    $m.Translate($size / 2, $size / 2); $m.Scale($scale, $scale)
    $m.Translate(-($bounds.X + $bounds.Width / 2), -($bounds.Y + $bounds.Height / 2))
    $fill.Transform($m); $line.Transform($m)
    $g.FillPath([System.Drawing.Brushes]::White, $fill)
    # Ince yerler kucuk boyutta kaybolmasin: merkez cizgisi boyunca yuvarlak uclu kalem
    $pw = if ($size -le 24) { [Math]::Max(1.3, $size * 0.075) } else { [Math]::Max(1.0, $size * 0.028) }
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), ([float]$pw)
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    $g.DrawPath($pen, $line)
    $pen.Dispose(); $fill.Dispose(); $line.Dispose(); $m.Dispose(); $g.Dispose()
    return $bmp
}

function New-Logo([int]$size) {
    if ($Style -eq 'Kalem') { return New-PenLogoBitmap $size }
    return New-LogoBitmap $size $Font
}

function New-LogoBitmap([int]$size, [string]$fontName) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.TextRenderingHint = 'AntiAliasGridFit'
    $g.InterpolationMode = 'HighQualityBicubic'
    $g.Clear([System.Drawing.Color]::Transparent)

    # Yuvarlatilmis siyah kare (kucuk boyutta koseler daha az yuvarlak)
    $r = [Math]::Max(2, [int]($size * 0.22))
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $path.AddArc(0, 0, $d, $d, 180, 90)
    $path.AddArc($size - $d - 1, 0, $d, $d, 270, 90)
    $path.AddArc($size - $d - 1, $size - $d - 1, $d, $d, 0, 90)
    $path.AddArc(0, $size - $d - 1, $d, $d, 90, 90)
    $path.CloseFigure()
    $g.FillPath([System.Drawing.Brushes]::Black, $path)

    # X'i path olarak ciz, sonra kareye ortala/olcekle
    $tp = New-Object System.Drawing.Drawing2D.GraphicsPath
    $ff = New-Object System.Drawing.FontFamily $fontName
    $style = [int][System.Drawing.FontStyle]::Bold
    if (-not $ff.IsStyleAvailable([System.Drawing.FontStyle]::Bold)) { $style = 0 }
    $tp.AddString('X', $ff, $style, 100, (New-Object System.Drawing.PointF 0, 0), [System.Drawing.StringFormat]::GenericTypographic)
    $bounds = $tp.GetBounds()
    $target = $size * 0.70
    $scale = $target / [Math]::Max($bounds.Width, $bounds.Height)
    $m = New-Object System.Drawing.Drawing2D.Matrix
    $m.Translate(($size / 2), ($size / 2))
    $m.Scale($scale, $scale)
    $m.Translate(-($bounds.X + $bounds.Width / 2), -($bounds.Y + $bounds.Height / 2))
    $tp.Transform($m)
    $g.FillPath([System.Drawing.Brushes]::White, $tp)
    # Kucuk boyutlarda ince imza cizgisi kaybolmasin diye hafif kontur
    if ($size -le 32) {
        $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), ([Math]::Max(0.6, $size / 40.0))
        $g.DrawPath($pen, $tp)
        $pen.Dispose()
    }
    $g.Dispose()
    return $bmp
}

function Get-PngBytes([System.Drawing.Bitmap]$bmp) {
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    return $ms.ToArray()
}

# 32bpp DIB (BITMAPINFOHEADER + BGRA alttan-uste + AND maskesi): eski API'ler icin en uyumlu ICO girdisi
function Get-DibBytes([System.Drawing.Bitmap]$bmp) {
    $w = $bmp.Width; $h = $bmp.Height
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter $ms
    $bw.Write([int]40); $bw.Write([int]$w); $bw.Write([int]($h * 2))
    $bw.Write([int16]1); $bw.Write([int16]32); $bw.Write([int]0)
    $maskStride = [int]([Math]::Ceiling($w / 32.0) * 4)
    $bw.Write([int]($w * $h * 4 + $maskStride * $h))
    $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0)
    for ($y = $h - 1; $y -ge 0; $y--) {
        for ($x = 0; $x -lt $w; $x++) {
            $c = $bmp.GetPixel($x, $y)
            $bw.Write([byte]$c.B); $bw.Write([byte]$c.G); $bw.Write([byte]$c.R); $bw.Write([byte]$c.A)
        }
    }
    $mask = New-Object byte[] ($maskStride * $h)
    for ($y = $h - 1; $y -ge 0; $y--) {
        $row = ($h - 1 - $y) * $maskStride
        for ($x = 0; $x -lt $w; $x++) {
            if ($bmp.GetPixel($x, $y).A -eq 0) { $mask[$row + [int][Math]::Floor($x / 8)] = $mask[$row + [int][Math]::Floor($x / 8)] -bor (0x80 -shr ($x % 8)) }
        }
    }
    $bw.Write($mask)
    $bw.Flush()
    return $ms.ToArray()
}

if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Force $OutDir | Out-Null }

if ($Preview) {
    # Ust satir koyu, alt satir acik zemin (gorev cubugu temasi): 128 + gercek ikon boyutlari 48..16
    $sheet = New-Object System.Drawing.Bitmap 420, 300
    $g = [System.Drawing.Graphics]::FromImage($sheet)
    $sizes = @(48, 32, 24, 20, 16)
    $rows = @([System.Drawing.Color]::FromArgb(32, 32, 32), [System.Drawing.Color]::FromArgb(238, 238, 238))
    for ($r = 0; $r -lt 2; $r++) {
        $bg = New-Object System.Drawing.SolidBrush $rows[$r]
        $g.FillRectangle($bg, 0, $r * 150, 420, 150); $bg.Dispose()
        $b = New-Logo 128; $g.DrawImage($b, 10, $r * 150 + 11, 128, 128); $b.Dispose()
        $x = 150
        foreach ($s in $sizes) {
            $b = New-Logo $s; $g.DrawImage($b, $x, $r * 150 + 75 - [int]($s / 2), $s, $s); $b.Dispose()
            $x += $s + 14
        }
    }
    $g.Dispose()
    $p = Join-Path $OutDir 'font-preview.png'
    $sheet.Save($p, [System.Drawing.Imaging.ImageFormat]::Png)
    Write-Output $p
    exit 0
}

$sizes = @(16, 20, 24, 32, 40, 48, 64, 256)
$entries = @()
foreach ($s in $sizes) {
    $bmp = New-Logo $s
    if ($s -ge 256) { $data = Get-PngBytes $bmp; $bmp.Save((Join-Path $OutDir 'logo256.png'), [System.Drawing.Imaging.ImageFormat]::Png) }
    else { $data = Get-DibBytes $bmp }
    $bmp.Dispose()
    $entries += , @($s, $data)
}

$icoPath = Join-Path $OutDir 'logo.ico'
$fs = [System.IO.File]::Create($icoPath)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([int16]0); $bw.Write([int16]1); $bw.Write([int16]$entries.Count)
$offset = 6 + 16 * $entries.Count
foreach ($e in $entries) {
    $s = $e[0]; $len = $e[1].Length
    $dim = if ($s -ge 256) { 0 } else { $s }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([int16]1); $bw.Write([int16]32); $bw.Write([int]$len); $bw.Write([int]$offset)
    $offset += $len
}
foreach ($e in $entries) { $bw.Write([byte[]]$e[1]) }
$bw.Close()
Write-Output $icoPath
