[CmdletBinding()]
param([string]$Source)
$ErrorActionPreference = 'Stop'
if (!$Source) { $Source = Join-Path $PSScriptRoot '..\..\src' }
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$Source = (Resolve-Path -LiteralPath $Source).Path
$sourceFiles = @(Get-ChildItem -LiteralPath $Source -Filter '*.cs' -File | ForEach-Object { $_.FullName })
$output = Join-Path $PSScriptRoot 'UiLab.exe'
$options = @('/nologo','/target:exe','/platform:x64','/optimize+','/warn:4','/langversion:5','/codepage:65001',
    '/main:DriverScope.UiLab',"/out:$output",'/r:System.Management.dll','/r:Microsoft.CSharp.dll',
    '/r:System.Xaml.dll','/r:System.Web.Extensions.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Net.Http.dll','/r:System.Xml.Linq.dll',
    "/win32icon:$Source\driv.ico","/win32manifest:$Source\app.manifest")
foreach ($lib in 'PresentationFramework','PresentationCore','WindowsBase','UIAutomationProvider','UIAutomationClient','UIAutomationTypes') {
    $options += "/r:$framework\WPF\$lib.dll"
}
foreach ($file in 'Theme.xaml','Main.xaml','Backups.xaml','SetupCenter.xaml','driv.ico') {
    $options += "/resource:$Source\$file,$file"
}
# Compile only. The runner is launched separately on the lab desktop in the Windows VM.
$options += "/resource:$PSScriptRoot\..\live\ReleasePin.txt,ReleasePin.txt"
& "$framework\csc.exe" @options @sourceFiles "$PSScriptRoot\..\live\ReleasePin.cs" "$PSScriptRoot\..\live\FirstRun.cs" "$PSScriptRoot\UiLab.cs"
if ($LASTEXITCODE -ne 0) { throw 'UiLab build failed.' }
Get-FileHash -LiteralPath $output -Algorithm SHA256
