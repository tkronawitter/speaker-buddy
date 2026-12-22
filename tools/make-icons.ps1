# Generates the Speaker Buddy icons (logo D, "face in the colour ring") with System.Drawing, no extra
# tools. The masters in assets/logo describe the same drawings on 64 x 64 units: speaker-buddy.svg and
# speaker-buddy-waiting.svg the large ones, -32 and -16 the small-size variants. The sizes between them
# are only in the tables below. Change a master, change this script too.
# Usage: pwsh tools/make-icons.ps1
# Writes assets/logo/speaker-buddy.ico (tray, program and setup) and speaker-buddy-waiting.ico (tray)
# with 16, 20, 24, 28, 32, 36, 40, 48 and 256 px: the notification area at 100, 125, 150, 175, 200,
# 225, 250 and 300 % scaling, and the large views.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$out = Join-Path $PSScriptRoot '..\assets\logo'
$sizes = 16, 20, 24, 28, 32, 36, 40, 48, 256

# Ring colours in the order purple, green, red. Up to 40 px purple and red are brighter than in the
# logo, so that every segment has a contrast of at least 3:1 on the light (F3F3F3) and on the dark
# (202020) taskbar; the logo purple has 1.9:1 on the dark one. The waiting grey reaches 3:1 on both too
$logoRing = '#8000a0', '#1a9e3a', '#c00000'
$smallRing = '#b03ad6', '#1a9e3a', '#e52b2b'
$waitingRing = '#808080', '#808080', '#808080'

# The logo from 48 px, in the 64 x 64 units of the SVG, with the eyes moved to whole units
$large = @{ Units = 64; Radius = 24; Ring = 10; Face = 16; Eye = 6; EyeX = 2; EyeY = -6; Smile = 'curve'; Colors = $logoRing }

# The logo up to 40 px, in pixels and set for each size, so that the eyes fall on whole pixels.
# Radius is the middle of the ring; EyeX and EyeY go from the centre to the inner and the upper edge
$small = @{
    16 = @{ Radius = 6.375;  Ring = 3.25; Face = 4;    Eye = 2; EyeX = 1; EyeY = -2; Smile = 'none' }
    20 = @{ Radius = 8;      Ring = 4;    Face = 5;    Eye = 2; EyeX = 1; EyeY = -3; Smile = 'pixels' }
    24 = @{ Radius = 9.625;  Ring = 4.75; Face = 6.25; Eye = 2; EyeX = 1; EyeY = -3; Smile = 'pixels' }
    28 = @{ Radius = 11.25;  Ring = 5.5;  Face = 7.25; Eye = 3; EyeX = 1; EyeY = -4; Smile = 'curve' }
    32 = @{ Radius = 12.75;  Ring = 6;    Face = 8.5;  Eye = 3; EyeX = 1; EyeY = -4; Smile = 'curve' }
    36 = @{ Radius = 14.375; Ring = 6.75; Face = 9.5;  Eye = 4; EyeX = 1; EyeY = -5; Smile = 'curve' }
    40 = @{ Radius = 16;     Ring = 7.5;  Face = 10.5; Eye = 4; EyeX = 1; EyeY = -5; Smile = 'curve' }
}

# Waiting for the timer, in pixels: a thin ring with three dots instead of the face. Another shape,
# because colour alone does not tell the states apart in greyscale or with a colour vision deficiency
$waiting = @{
    16  = @{ Radius = 7;      Ring = 2;  Dot = 2;  Step = 3 }
    20  = @{ Radius = 9;      Ring = 2;  Dot = 2;  Step = 4 }
    24  = @{ Radius = 11;     Ring = 2;  Dot = 4;  Step = 5 }
    28  = @{ Radius = 12.5;   Ring = 3;  Dot = 4;  Step = 6 }
    32  = @{ Radius = 14.25;  Ring = 3;  Dot = 4;  Step = 6 }
    36  = @{ Radius = 16.25;  Ring = 3;  Dot = 4;  Step = 7 }
    40  = @{ Radius = 17.75;  Ring = 4;  Dot = 6;  Step = 8 }
    48  = @{ Radius = 21.75;  Ring = 4;  Dot = 6;  Step = 9 }
    256 = @{ Radius = 115;    Ring = 22; Dot = 32; Step = 50 }
}

function Color([string] $hex) { [System.Drawing.ColorTranslator]::FromHtml($hex) }

# A transparent size x size bitmap and its graphics, with units x units as coordinates
function New-Canvas([int] $size, [int] $units) {
    $bitmap = [System.Drawing.Bitmap]::new($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bitmap)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.ScaleTransform($size / $units, $size / $units)
    return $bitmap, $g
}

# Three segments of 110 degrees (46 on the circumference 2*pi*24), starting at 12 o'clock and
# every 120 degrees clockwise: purple, green, red
function Draw-Ring($g, $center, $radius, $width, $colors) {
    [single] $corner = $center - $radius
    [single] $diameter = 2 * $radius
    $starts = -90, 30, 150
    for ($i = 0; $i -lt 3; $i++) {
        $pen = [System.Drawing.Pen]::new((Color $colors[$i]), $width)
        $g.DrawArc($pen, $corner, $corner, $diameter, $diameter, $starts[$i], 110)
        $pen.Dispose()
    }
}

# A round dot; up to 2 px a square, which stays sharp. [single] here and in Draw-Ring: with mixed
# number types PowerShell may pick the overload for whole numbers and round the shape
function Draw-Dot($g, $brush, [single] $x, [single] $y, [single] $diameter) {
    if ($diameter -le 2) { $g.FillRectangle($brush, $x, $y, $diameter, $diameter) }
    else { $g.FillEllipse($brush, $x, $y, $diameter, $diameter) }
}

function Draw-Logo([int] $size) {
    $shape = if ($size -le 40) { $small[$size] + @{ Units = $size; Colors = $smallRing } } else { $large }
    $bitmap, $g = New-Canvas $size $shape.Units
    $c = $shape.Units / 2
    Draw-Ring $g $c $shape.Radius $shape.Ring $shape.Colors

    $face = [System.Drawing.SolidBrush]::new((Color '#141414'))
    Draw-Dot $g $face ($c - $shape.Face) ($c - $shape.Face) (2 * $shape.Face)
    $face.Dispose()

    $eye = $shape.Eye
    $white = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::White)
    Draw-Dot $g $white ($c - $shape.EyeX - $eye) ($c + $shape.EyeY) $eye
    Draw-Dot $g $white ($c + $shape.EyeX) ($c + $shape.EyeY) $eye
    $white.Dispose()

    if ($shape.Smile -eq 'pixels') {
        # A row of 4 pixels with raised corners; a curve would blur at this size
        $brush = [System.Drawing.SolidBrush]::new((Color '#1a9e3a'))
        $g.FillRectangle($brush, $c - 3, $c, 1, 1)
        $g.FillRectangle($brush, $c + 2, $c, 1, 1)
        $g.FillRectangle($brush, $c - 2, $c + 1, 4, 1)
        $brush.Dispose()
    }
    elseif ($shape.Smile -eq 'curve') {
        # The SVG's quadratic smile M25 36 q7 6 14 0 as the equivalent cubic Bezier
        $u = $shape.Units / 64
        $pen = [System.Drawing.Pen]::new((Color '#1a9e3a'), 3.5 * $u)
        $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
        $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
        [single[]] $p = foreach ($v in 25, 36, (25 + 14 / 3), 40, (39 - 14 / 3), 40, 39, 36) { $v * $u }
        $g.DrawBezier($pen, $p[0], $p[1], $p[2], $p[3], $p[4], $p[5], $p[6], $p[7])
        $pen.Dispose()
    }
    $g.Dispose()
    return $bitmap
}

function Draw-Waiting([int] $size) {
    $shape = $waiting[$size]
    $bitmap, $g = New-Canvas $size $size
    $c = $size / 2
    Draw-Ring $g $c $shape.Radius $shape.Ring $waitingRing
    $brush = [System.Drawing.SolidBrush]::new((Color $waitingRing[0]))
    foreach ($i in -1, 0, 1) {
        Draw-Dot $g $brush ($c + $i * $shape.Step - $shape.Dot / 2) ($c - $shape.Dot / 2) $shape.Dot
    }
    $brush.Dispose()
    $g.Dispose()
    return $bitmap
}

# One icon image: PNG for 256 px, a 32-bit DIB with an empty AND mask below that
function Icon-Image([System.Drawing.Bitmap] $bitmap) {
    $size = $bitmap.Width
    $stream = [IO.MemoryStream]::new()
    if ($size -ge 256) {
        $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
        return , $stream.ToArray()
    }
    $writer = [IO.BinaryWriter]::new($stream)
    $maskStride = [int]([Math]::Ceiling($size / 32.0) * 4)
    # BITMAPINFOHEADER; the height counts the colour rows and the mask rows
    $writer.Write([uint32]40); $writer.Write([int32]$size); $writer.Write([int32]($size * 2))
    $writer.Write([uint16]1); $writer.Write([uint16]32); $writer.Write([uint32]0)
    $writer.Write([uint32]($size * $size * 4 + $maskStride * $size))
    $writer.Write([int32]0); $writer.Write([int32]0); $writer.Write([uint32]0); $writer.Write([uint32]0)
    for ($y = $size - 1; $y -ge 0; $y--) {
        for ($x = 0; $x -lt $size; $x++) {
            $p = $bitmap.GetPixel($x, $y)
            $writer.Write([byte]$p.B); $writer.Write([byte]$p.G); $writer.Write([byte]$p.R); $writer.Write([byte]$p.A)
        }
    }
    $writer.Write([byte[]]::new($maskStride * $size))
    $writer.Flush()
    return , $stream.ToArray()
}

function Write-Icon([string] $path, [scriptblock] $draw) {
    $images = foreach ($size in $sizes) {
        $bitmap = & $draw $size
        , (Icon-Image $bitmap)
        $bitmap.Dispose()
    }
    $stream = [IO.File]::Create($path)
    $writer = [IO.BinaryWriter]::new($stream)
    $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $dimension = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
        $writer.Write([byte]$dimension); $writer.Write([byte]$dimension)
        $writer.Write([byte]0); $writer.Write([byte]0)
        $writer.Write([uint16]1); $writer.Write([uint16]32)
        $writer.Write([uint32]$images[$i].Length); $writer.Write([uint32]$offset)
        $offset += $images[$i].Length
    }
    foreach ($image in $images) { $writer.Write($image) }
    $writer.Dispose()
    '{0} ({1} bytes)' -f $path, (Get-Item $path).Length
}

Write-Icon (Join-Path $out 'speaker-buddy.ico') { param($size) Draw-Logo $size }
Write-Icon (Join-Path $out 'speaker-buddy-waiting.ico') { param($size) Draw-Waiting $size }
