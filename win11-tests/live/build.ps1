$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$output = Join-Path $PSScriptRoot 'LiveClick.exe'
$options = @('/nologo','/target:exe','/platform:x64','/langversion:5','/optimize+','/warn:4','/codepage:65001',
    "/out:$output","/r:$framework\WPF\UIAutomationClient.dll","/r:$framework\WPF\UIAutomationTypes.dll",
    "/r:$framework\WPF\WindowsBase.dll")
# Standalone observer. No application source code or alternate entry point in this binary.
$options += "/resource:$PSScriptRoot\ReleasePin.txt,ReleasePin.txt"
& "$framework\csc.exe" @options "$PSScriptRoot\ReleasePin.cs" "$PSScriptRoot\FirstRun.cs" "$PSScriptRoot\LiveClick.cs"
if ($LASTEXITCODE -ne 0) { throw 'LiveClick build failed.' }
Get-FileHash -LiteralPath $output -Algorithm SHA256
