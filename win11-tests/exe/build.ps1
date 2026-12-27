[CmdletBinding()]
param([string]$Source, [string]$Packages)
$ErrorActionPreference = 'Stop'
if (!$Source) { $Source = Join-Path $PSScriptRoot '..\..\src' }
if (!$Packages) { $Packages = Join-Path $PSScriptRoot '..\packages' }
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$Source = (Resolve-Path -LiteralPath $Source).Path
$sourceFiles = @(Get-ChildItem -LiteralPath $Source -Filter '*.cs' -File | ForEach-Object { $_.FullName })
$output = Join-Path $PSScriptRoot 'ExeLab.exe'
$options = @('/nologo','/target:exe','/platform:x64','/optimize+','/warn:4','/langversion:5','/codepage:65001',
    '/main:DriverScope.ExeLab','/define:DRIVERSCOPE_EXE_LAB',"/out:$output",'/r:System.Management.dll','/r:Microsoft.CSharp.dll',
    '/r:System.Xaml.dll','/r:System.Web.Extensions.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Net.Http.dll','/r:System.Xml.Linq.dll',
    "/win32manifest:$Source\app.manifest")
foreach ($lib in 'PresentationFramework','PresentationCore','WindowsBase') {
    $options += "/r:$framework\WPF\$lib.dll"
}
$pin = Join-Path $PSScriptRoot '..\live\ReleasePin.txt'
$identity = @(Get-Content -LiteralPath $pin -Encoding UTF8)
if ($identity.Count -ne 2 -or $identity[1] -notmatch '^[A-F0-9]{64}$') { throw 'Malformed release pin.' }
$options += "/resource:$pin,ReleasePin.txt"
foreach ($brand in 'AMD','NVIDIA'){
    $approval=Join-Path $Packages "$brand.verified.json"
    $info=Get-Content -LiteralPath $approval -Raw |ConvertFrom-Json
    if($info.vendor -ne $brand -or $info.signatureStatus -ne 'Valid' -or $info.driverScopeResult -ne 'PASS'){throw 'Host package approval missing.'}
    if($info.driverScopeSha256 -ne $identity[1]){throw "Stale package approval for $brand. Check ReleasePin.txt."}
    $options += "/resource:$approval,$brand.json"
}
& "$framework\csc.exe" @options @sourceFiles "$PSScriptRoot\..\live\ReleasePin.cs" "$PSScriptRoot\ExeLab.cs"
if ($LASTEXITCODE -ne 0) { throw 'ExeLab compile failed.' }
Get-FileHash -LiteralPath $output -Algorithm SHA256
