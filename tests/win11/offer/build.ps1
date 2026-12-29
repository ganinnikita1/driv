[CmdletBinding()]
param([string]$Source, [string]$Observer)
$ErrorActionPreference = 'Stop'
if (!$Source) { $Source = Join-Path $PSScriptRoot '..\..\..\src' }
if (!$Observer) { $Observer = Join-Path $PSScriptRoot '..\live\LiveClick.cs' }
. (Join-Path $PSScriptRoot '..\..\..\build\Compiler.ps1')
$framework = Get-DrivFramework
$Source = (Resolve-Path -LiteralPath $Source).Path
$output = Join-Path $PSScriptRoot 'OfferClick.exe'
# Reuse the read-only LiveClick observer in the new executable only. No changes to either original.
$base = Get-Content -Raw -Encoding UTF8 -LiteralPath $Observer
$anchor = 'Require(cancel != null, "Cannot identify safe preview cancellation.");'
if (-not $base.Contains($anchor)) { throw 'Review LiveClick preview before integrating this test.' }
$base = $base.Replace('internal static class LiveClick', 'internal static partial class LiveClick')
$base = $base.Replace($anchor, $anchor + ' if (!partial && Offer(dialog, cancel)) return;')
$base = $base.Replace('live.log', 'offer.log').Replace('no consent or additional driv process observed','offer outcome logged separately')
$generated = Join-Path $PSScriptRoot 'LiveBase.g.cs'
Set-Content -LiteralPath $generated -Encoding UTF8 -Value $base
$common = @(Get-DrivBuildOptions -Source $Source -Platform x64 -WithoutResources -Automation UIAutomationProvider,UIAutomationClient,UIAutomationTypes)
$options = @('/main:LiveClick',"/out:$output")
$options += "/resource:$PSScriptRoot\..\live\ReleasePin.txt,ReleasePin.txt"
& "$framework\csc.exe" /target:exe @options @common $generated "$PSScriptRoot\..\live\ReleasePin.cs" "$PSScriptRoot\..\live\FirstRun.cs" "$PSScriptRoot\OfferClick.cs"
if ($LASTEXITCODE -ne 0) { throw 'OfferClick build failed.' }
Get-FileHash -LiteralPath $output -Algorithm SHA256
