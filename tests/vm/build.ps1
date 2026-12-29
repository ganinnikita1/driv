[CmdletBinding()]
param([string]$Source)
$ErrorActionPreference = 'Stop'
if (!$Source) { $Source = Join-Path $PSScriptRoot '..\..\src' }
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$sourceFiles = @(Get-ChildItem -LiteralPath $Source -Filter '*.cs' -File -Recurse | ForEach-Object { $_.FullName })
$output = Join-Path $PSScriptRoot 'DSLab.exe'
# This script compiles the dedicated guest entry point. It never runs it.
& "$framework\csc.exe" /nologo /target:exe /platform:x64 /langversion:5 /optimize+ /warn:4 /codepage:65001 `
    /main:DriverScope.GuestTest /define:DRIVERSCOPE_VM_TEST "/out:$output" "/win32manifest:$Source\app.manifest" `
    /r:System.ServiceProcess.dll /r:System.Management.dll /r:Microsoft.CSharp.dll /r:System.Xaml.dll /r:System.Web.Extensions.dll `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Net.Http.dll /r:System.Xml.Linq.dll "/r:$framework\WPF\PresentationFramework.dll" `
    "/r:$framework\WPF\PresentationCore.dll" "/r:$framework\WPF\WindowsBase.dll" `
    @sourceFiles "$PSScriptRoot\GuestTest.cs"
if ($LASTEXITCODE -ne 0) { throw 'Guest runner build failed.' }
Get-FileHash -LiteralPath $output -Algorithm SHA256
