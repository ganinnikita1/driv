[CmdletBinding()]
param([string]$Source, [string]$Observer)
$ErrorActionPreference = 'Stop'
if (!$Source) { $Source = Join-Path $PSScriptRoot '..\..\src' }
if (!$Observer) { $Observer = Join-Path $PSScriptRoot '..\live\LiveClick.cs' }
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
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
$options = @('/nologo','/target:exe','/platform:x64','/optimize+','/warn:4','/langversion:5','/codepage:65001',
    '/main:LiveClick',"/out:$output",'/r:System.Management.dll','/r:Microsoft.CSharp.dll',
    '/r:System.Xaml.dll','/r:System.Web.Extensions.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Net.Http.dll','/r:System.Xml.Linq.dll',
    "/win32manifest:$Source\app.manifest")
foreach ($lib in 'PresentationFramework','PresentationCore','WindowsBase','UIAutomationProvider','UIAutomationClient','UIAutomationTypes') {
    $options += "/r:$framework\WPF\$lib.dll"
}
$files = @(Get-ChildItem -LiteralPath $Source -Filter '*.cs' -File | ForEach-Object { $_.FullName })
$options += "/resource:$PSScriptRoot\..\live\ReleasePin.txt,ReleasePin.txt"
& "$framework\csc.exe" @options @files $generated "$PSScriptRoot\..\live\ReleasePin.cs" "$PSScriptRoot\..\live\FirstRun.cs" "$PSScriptRoot\OfferClick.cs"
if ($LASTEXITCODE -ne 0) { throw 'OfferClick build failed.' }
Get-FileHash -LiteralPath $output -Algorithm SHA256
