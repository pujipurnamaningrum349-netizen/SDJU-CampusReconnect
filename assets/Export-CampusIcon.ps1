param(
    [Parameter(Mandatory = $true)][string]$Svg,
    [Parameter(Mandatory = $true)][string]$Icon,
    [Parameter(Mandatory = $true)][string]$Preview
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase
[xml]$document = [IO.File]::ReadAllText($Svg)
$namespace = New-Object Xml.XmlNamespaceManager($document.NameTable)
$namespace.AddNamespace('s', 'http://www.w3.org/2000/svg')

function Get-Brush([string]$fill) {
    if ($fill -eq 'none' -or $fill -eq '') { return $null }
    if ($fill -ne 'url(#blue)') {
        return [Windows.Media.SolidColorBrush]::new([Windows.Media.ColorConverter]::ConvertFromString($fill))
    }
    $gradient = [Windows.Media.LinearGradientBrush]::new()
    $gradient.StartPoint = [Windows.Point]::new(0, 0)
    $gradient.EndPoint = [Windows.Point]::new(1, 1)
    foreach ($stop in $document.SelectNodes('//s:linearGradient/s:stop', $namespace)) {
        $color = [Windows.Media.ColorConverter]::ConvertFromString($stop.GetAttribute('stop-color'))
        $gradient.GradientStops.Add([Windows.Media.GradientStop]::new($color, [double]$stop.offset))
    }
    return $gradient
}

function Convert-ToPng([int]$size) {
    $visual = [Windows.Media.DrawingVisual]::new()
    $draw = $visual.RenderOpen()
    $draw.PushTransform([Windows.Media.ScaleTransform]::new($size / 128.0, $size / 128.0))
    foreach ($node in $document.SelectNodes('/s:svg/*[self::s:rect or self::s:path]', $namespace)) {
        $brush = Get-Brush $node.GetAttribute('fill')
        if ($node.LocalName -eq 'rect') {
            $bounds = [Windows.Rect]::new([double]$node.x, [double]$node.y, [double]$node.width, [double]$node.height)
            $draw.DrawRoundedRectangle($brush, $null, $bounds, [double]$node.rx, [double]$node.rx)
            continue
        }
        $pen = $null
        if ($node.HasAttribute('stroke')) {
            $pen = [Windows.Media.Pen]::new((Get-Brush $node.GetAttribute('stroke')), [double]$node.GetAttribute('stroke-width'))
            $pen.StartLineCap = 'Round'
            $pen.EndLineCap = 'Round'
            $pen.LineJoin = 'Round'
        }
        $draw.DrawGeometry($brush, $pen, [Windows.Media.Geometry]::Parse($node.d))
    }
    $draw.Pop()
    $draw.Close()
    $render = [Windows.Media.Imaging.RenderTargetBitmap]::new($size, $size, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
    $render.Render($visual)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($render))
    $buffer = [IO.MemoryStream]::new()
    try {
        $encoder.Save($buffer)
        return ,$buffer.ToArray()
    }
    finally {
        $buffer.Dispose()
    }
}

$sizes = @(16, 20, 24, 32, 40, 48, 64, 96, 128, 256)
$images = @{}
foreach ($size in $sizes) {
    $images[$size] = Convert-ToPng $size
}
[IO.File]::WriteAllBytes($Preview, $images[128])

$writer = [IO.BinaryWriter]::new([IO.File]::Create($Icon))
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    foreach ($size in $sizes) {
        $dimension = [byte]($size % 256)
        $writer.Write([byte[]]@($dimension, $dimension, 0, 0))
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([uint32]$images[$size].Length)
        $writer.Write([uint32]$offset)
        $offset += $images[$size].Length
    }
    foreach ($size in $sizes) {
        $writer.Write([byte[]]$images[$size])
    }
}
finally {
    $writer.Dispose()
}
