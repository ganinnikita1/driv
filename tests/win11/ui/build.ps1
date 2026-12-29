[CmdletBinding()]
param([string]$Source)
$ErrorActionPreference = 'Stop'
if (!$Source) { $Source = Join-Path $PSScriptRoot '..\..\..\src' }
. (Join-Path $PSScriptRoot '..\..\..\build\Compiler.ps1')
$framework = Get-DrivFramework
$Source = (Resolve-Path -LiteralPath $Source).Path
$output = Join-Path $PSScriptRoot 'UiLab.exe'
$common = @(Get-DrivBuildOptions -Source $Source -Platform x64 -Automation UIAutomationProvider,UIAutomationClient,UIAutomationTypes)
$options = @('/main:DriverScope.UiLab',"/out:$output")
# Compile only. The runner is launched separately on the lab desktop in the Windows VM.
$options += "/resource:$PSScriptRoot\..\live\ReleasePin.txt,ReleasePin.txt"
& "$framework\csc.exe" /target:exe @options @common "$PSScriptRoot\..\live\ReleasePin.cs" "$PSScriptRoot\..\live\FirstRun.cs" "$PSScriptRoot\UiLab.cs"
if ($LASTEXITCODE -ne 0) { throw 'UiLab build failed.' }
Get-FileHash -LiteralPath $output -Algorithm SHA256
