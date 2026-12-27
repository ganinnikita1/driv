[CmdletBinding()]
param([switch]$Stress,[string]$OutputDirectory = (Join-Path $env:TEMP ('driv-UI-' + [guid]::NewGuid().ToString('N'))))
$ErrorActionPreference = 'Stop'
$root = (Get-Item -LiteralPath "$PSScriptRoot\..").FullName
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$target = (New-Item -ItemType Directory -Path $OutputDirectory -ErrorAction Stop).FullName
Push-Location -LiteralPath $root
try {
    $options = @('/nologo','/target:exe','/platform:x64','/optimize+','/warn:4','/codepage:65001',
        '/main:DriverScope.InterfaceChecks',"/out:$target\InterfaceChecks.exe",
        '/r:System.Management.dll','/r:Microsoft.CSharp.dll','/r:System.Xaml.dll','/r:System.Web.Extensions.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Net.Http.dll','/r:System.Xml.Linq.dll',
        "/r:$framework\WPF\PresentationFramework.dll","/r:$framework\WPF\PresentationCore.dll","/r:$framework\WPF\WindowsBase.dll",
        '/resource:src\Theme.xaml,Theme.xaml','/resource:src\Main.xaml,Main.xaml','/resource:src\Backups.xaml,Backups.xaml','/resource:src\SetupCenter.xaml,SetupCenter.xaml','/resource:src\driv.ico,driv.ico',
        '/win32manifest:src\app.manifest','src\*.cs','visual-tests\InterfaceChecks.cs')
    if ($Stress) { $options += @('/define:DRIV_STRESS','visual-tests\SetupStress.cs') }
    & "$framework\csc.exe" @options
    if ($LASTEXITCODE -ne 0) { throw 'UI build failed.' }
    Set-Location -LiteralPath $target
    & "$target\InterfaceChecks.exe"
    if ($LASTEXITCODE -ne 0) { throw 'UI tests failed.' }
    "Results in $target"
} finally { Pop-Location }
