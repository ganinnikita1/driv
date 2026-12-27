[CmdletBinding()]
param([string]$Destination = (Join-Path $PSScriptRoot '..\src\driv.ico'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
$xml = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Icon.xaml'))
$sizes = 16,20,24,32,40,48,64,96,128,256
$images = foreach ($size in $sizes) {
    $visual = [Windows.Markup.XamlReader]::Parse($xml)
    $visual.Measure([Windows.Size]::new($size,$size))
    $visual.Arrange([Windows.Rect]::new(0,0,$size,$size))
    $visual.UpdateLayout()
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($size,$size,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $png = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = [IO.MemoryStream]::new()
    $png.Save($stream)
    [PSCustomObject]@{Size=$size;Bytes=$stream.ToArray()}
    $stream.Dispose()
}
$writer = [IO.BinaryWriter]::new([IO.File]::Create($Destination))
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Length)
    $offset=6+16*$sizes.Length
    foreach($image in $images) {
        $writer.Write([byte]($image.Size%256))
        $writer.Write([byte]($image.Size%256))
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([int]$image.Bytes.Length)
        $writer.Write([int]$offset)
        $offset+=$image.Bytes.Length
    }
    foreach($image in $images) { $writer.Write([byte[]]$image.Bytes) }
} finally { $writer.Dispose() }
