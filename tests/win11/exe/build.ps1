[CmdletBinding()]
param([string]$Source, [string]$Packages)
$ErrorActionPreference = 'Stop'
if (!$Source) { $Source = Join-Path $PSScriptRoot '..\..\..\src' }
if (!$Packages) { $Packages = Join-Path $PSScriptRoot '..\packages' }
. (Join-Path $PSScriptRoot '..\..\..\build\Compiler.ps1')
$framework = Get-DrivFramework
$Source = (Resolve-Path -LiteralPath $Source).Path
$output = Join-Path $PSScriptRoot 'ExeLab.exe'
$common = @(Get-DrivBuildOptions -Source $Source -Platform x64 -WithoutResources)
$options = @('/main:DriverScope.ExeLab','/define:DRIVERSCOPE_EXE_LAB',"/out:$output")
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
& "$framework\csc.exe" /target:exe @options @common "$PSScriptRoot\..\live\ReleasePin.cs" "$PSScriptRoot\ExeLab.cs"
if ($LASTEXITCODE -ne 0) { throw 'ExeLab compile failed.' }
Get-FileHash -LiteralPath $output -Algorithm SHA256
