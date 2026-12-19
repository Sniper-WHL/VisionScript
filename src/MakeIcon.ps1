# Render the vector mark for the Windows shell. Run in Windows PowerShell, STA.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
$source = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'VisionMark.xaml'))
$sizes = @(16,20,24,32,40,48,64,96,128,256)
$frames = New-Object System.Collections.ArrayList
foreach ($size in $sizes) {
    $canvas = [Windows.Markup.XamlReader]::Parse($source)
    $view = New-Object Windows.Controls.Viewbox
    $view.Child = $canvas
    $dim = [Windows.Size]::new($size,$size)
    $view.Measure($dim)
    $view.Arrange([Windows.Rect]::new(0,0,$size,$size))
    $view.UpdateLayout()
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($size,$size,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($view)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = [IO.MemoryStream]::new()
    $encoder.Save($stream)
    [void]$frames.Add($stream.ToArray())
    $stream.Dispose()
}
$writer = [IO.BinaryWriter]::new([IO.File]::Create((Join-Path $PSScriptRoot 'VisionScript.ico')))
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i=0; $i -lt $sizes.Count; $i++) {
        $n = [byte]($sizes[$i] % 256)
        $writer.Write($n)
        $writer.Write($n)
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([int]$frames[$i].Length)
        $writer.Write([int]$offset)
        $offset += $frames[$i].Length
    }
    foreach ($frame in $frames) { $writer.Write([byte[]]$frame) }
} finally { $writer.Dispose() }
