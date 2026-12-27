[CmdletBinding()]
param(
    [string]$Compiler,
    [string]$OutputDirectory = (Split-Path -Parent $PSScriptRoot),
    [string]$IntermediateDirectory = (Join-Path ([IO.Path]::GetTempPath()) 'driv-Build')
)
$ErrorActionPreference = 'Stop'
$file = Get-Item -LiteralPath (Join-Path $PSScriptRoot '..\driv.exe')
if ($file.VersionInfo.ProductName -cne 'driv') { throw 'Expected a driv build.' }
if (-not $Compiler) {
    $iscc = Get-Command ISCC.exe -CommandType Application -ErrorAction SilentlyContinue
    if ($iscc) {
        $Compiler = $iscc.Source
    } else {
        foreach ($base in @(${env:ProgramFiles(x86)}, $env:ProgramFiles, "$env:LOCALAPPDATA\Programs")) {
            if (-not $base) { continue }
            $candidate = Join-Path $base 'Inno Setup 6\ISCC.exe'
            if (Test-Path -LiteralPath $candidate -PathType Leaf) { $Compiler = $candidate; break }
        }
    }
}
if (-not $Compiler) { throw 'Install Inno Setup 6.7.4 or pass -Compiler <path to ISCC.exe>.' }
$compilerPath = (Get-Item -LiteralPath $Compiler).FullName
$outDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
[void][System.IO.Directory]::CreateDirectory($outDir)

# Inno's wizard accepts PNG. Use the largest frame of the actual application icon.
Add-Type -AssemblyName PresentationCore
$artDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($IntermediateDirectory)
[void][System.IO.Directory]::CreateDirectory($artDir)
$icon = Get-Item -LiteralPath (Join-Path $PSScriptRoot '..\src\driv.ico')
$decoder = [System.Windows.Media.Imaging.IconBitmapDecoder]::new(
    [uri]$icon.FullName, [System.Windows.Media.Imaging.BitmapCreateOptions]::PreservePixelFormat,
    [System.Windows.Media.Imaging.BitmapCacheOption]::OnLoad)
$png = [System.Windows.Media.Imaging.PngBitmapEncoder]::new()
$png.Frames.Add(($decoder.Frames | Sort-Object PixelWidth -Descending | Select-Object -First 1))
$imagePath = Join-Path $artDir 'driv.png'
$stream = [IO.File]::Create($imagePath)
try { $png.Save($stream) } finally { $stream.Dispose() }

& $compilerPath /Q "/O$outDir" "/DAppIconPng=$imagePath" (Join-Path $PSScriptRoot 'driv.iss')
if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE." }
$version = [version]$file.VersionInfo.FileVersion
$release = if ($version.Revision -eq 0) { $version.ToString(3) } else { $version.ToString() }
$setup = Get-Item -LiteralPath (Join-Path $outDir "driv-$release-Setup.exe")
if ([version]$setup.VersionInfo.FileVersion -ne $version) { throw 'Installer version mismatch.' }
$setup
