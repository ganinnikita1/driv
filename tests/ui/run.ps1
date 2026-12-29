[CmdletBinding()]
param([switch]$Stress,[string]$OutputDirectory = (Join-Path $env:TEMP ('driv-UI-' + [guid]::NewGuid().ToString('N'))))
$ErrorActionPreference = 'Stop'
$root = (Get-Item -LiteralPath "$PSScriptRoot\..\..").FullName
. (Join-Path $root 'build\Compiler.ps1')
$framework = Get-DrivFramework
$target = (New-Item -ItemType Directory -Path $OutputDirectory -ErrorAction Stop).FullName
Push-Location -LiteralPath $root
try {
    $common = @(Get-DrivBuildOptions -Platform x64)
    $options = @('/main:DriverScope.InterfaceChecks',"/out:$target\InterfaceChecks.exe",'tests\ui\InterfaceChecks.cs')
    if ($Stress) { $options += @('/define:DRIV_STRESS','tests\ui\SetupStress.cs') }
    & "$framework\csc.exe" /target:exe @options @common
    if ($LASTEXITCODE -ne 0) { throw 'UI build failed.' }
    Set-Location -LiteralPath $target
    & "$target\InterfaceChecks.exe"
    if ($LASTEXITCODE -ne 0) { throw 'UI tests failed.' }
    "Results in $target"
} finally { Pop-Location }
