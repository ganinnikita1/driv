[CmdletBinding()]
param([string]$OutputDirectory = (Join-Path $env:TEMP ('driv-restore-' + [guid]::NewGuid().ToString('N'))))
$ErrorActionPreference='Stop'
$directory = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$framework=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$src=Join-Path $PSScriptRoot '..\..\src\UI'
foreach($name in 'Backups.xaml','Theme.xaml') { Copy-Item -LiteralPath (Join-Path $src $name) -Destination $directory }
# Compile the real BackupView selection, filter, click and closing handlers in isolation.
# Neither the storage implementation nor Dashboard, UAC, driver or native dialog code is linked.
$view=Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $src 'BackupView.cs')
$start=$view.IndexOf('internal sealed class BackupView')
$end=$view.IndexOf('async void Verify()')
if($start -lt 0 -or $end -le $start){throw 'Unexpected view structure'}
$view=$view.Substring(0,$view.IndexOf('internal sealed partial class Dashboard'))+$view.Substring($start,$end-$start)
$view=$view.Replace('public BackupRecord Open() { window.ShowDialog(); return chosen; }','internal Window VirtualWindow {get{return window;}} internal BackupRecord Choice {get{return chosen;}}')
$view=$view.Replace('Directory.Exists(BackupStore.Root)','false')
$view=$view.Replace('BackupStore.ReadAll()','BackupActionChecks.Records')
$view=$view.Replace('Program.Open(window,BackupStore.Root)','Blocked()')
$view=$view.Replace('MessageBox.Show(','BlockedPrompt(')
if($view -match 'BackupStore|window\.Show|Elevated|Directory\.|MessageBox\.') {throw 'Boundary guard failed'}
$view += @'
        static void Blocked() { throw new Exception("No external actions allowed."); }
        static MessageBoxResult BlockedPrompt(params object[] args) { Blocked(); return MessageBoxResult.No; }
        void Save(Device d) { Blocked(); }
        void Verify() { Blocked(); }
    }
}
'@
Set-Content -Encoding UTF8 -LiteralPath "$directory\View.cs" -Value $view
Copy-Item -LiteralPath "$PSScriptRoot\BackupActionChecks.cs" -Destination $directory
Push-Location -LiteralPath $directory
try {
    $options=@('/nologo','/target:exe','/platform:x64','/warn:4','/codepage:65001','/out:BackupActionChecks.exe',
        '/r:System.Xaml.dll',"/r:$framework\WPF\PresentationFramework.dll","/r:$framework\WPF\PresentationCore.dll",
        "/r:$framework\WPF\WindowsBase.dll","/r:$framework\WPF\UIAutomationTypes.dll","/r:$framework\WPF\UIAutomationProvider.dll",
        '/resource:Backups.xaml,Backups.xaml','/resource:Theme.xaml,Theme.xaml','View.cs','BackupActionChecks.cs')
    & "$framework\csc.exe" @options
    if ($LASTEXITCODE -ne 0) {throw 'Build failed'}
    & "$directory\BackupActionChecks.exe" | Tee-Object -FilePath 'checks.txt'
    if ($LASTEXITCODE -ne 0) {throw 'Backup selection checks failed'}
    "Results in $directory"
} finally {Pop-Location}
