[CmdletBinding()]
param([string]$OutputDirectory = (Join-Path $env:TEMP ('driv-queue-' + [guid]::NewGuid().ToString('N'))),
      [switch]$Stress)
$ErrorActionPreference = 'Stop'
$root = (Get-Item -LiteralPath "$PSScriptRoot\..").FullName
$target = (New-Item -ItemType Directory -Path $OutputDirectory -ErrorAction Stop).FullName
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
Push-Location -LiteralPath $root
try {
    # Keep the application unchanged. Substitute the native dialog host in a
    # generated test copy, and fail closed at the elevation boundary.
    $queue = Get-Content -LiteralPath 'src\QueueView.cs' -Raw -Encoding UTF8
    $changes = [ordered]@{
        'static Window Dialog(' = 'static QueueTestWindow Dialog('
        'var window=new Window{Icon=' = 'var window=new QueueTestWindow{Icon='
        'RunElevated("--batch " + String.Join(" ",selection.Select(e=>e.Id)));' = 'throw new InvalidOperationException("Elevation prohibited in the queue test.");'
    }
    foreach ($pattern in $changes.Keys) {
        if ([regex]::Matches($queue,[regex]::Escape($pattern)).Count -ne 1) {throw "Review queue test adapter for $pattern"}
        $queue = $queue.Replace($pattern,$changes[$pattern])
    }
    $generated = Join-Path $target 'QueueView.test.cs'
    Set-Content -LiteralPath $generated -Encoding UTF8 -Value $queue
    $skip = @('QueueView.cs')
    $extra = @()
    if ($Stress) {
        # Leave the click, busy state, scanner orchestration, review and planning logic intact.
        # Replace the actual system queries in the test copy before the compiler sees it.
        $adapters = @{
            'Program.cs' = [ordered]@{
                'localQuery.Run(Inventory.Read,' = 'localQuery.Run(QueueFixtures.Inventory,'
                'WindowsUpdates.Search(null)' = 'QueueFixtures.Windows()'
                'TimeSpan.FromMinutes(20)' = 'QueueFixtures.UpdateLimit'
                'try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }' = 'try { QueueFixtures.Link(url); }'
                'Details.Package(Window, selected, false)' = 'QueueFixtures.Details(selected)'
            }
            'Vendors.cs' = [ordered]@{
                'Collect(snapshot,component)' = 'QueueFixtures.Catalog(snapshot,component)'
                'TimeSpan.FromMinutes(20)' = 'QueueFixtures.CatalogLimit'
            }
        }
        foreach ($file in $adapters.Keys) {
            $source = Get-Content -LiteralPath (Join-Path 'src' $file) -Raw -Encoding UTF8
            foreach ($pattern in $adapters[$file].Keys) {
                if ([regex]::Matches($source,[regex]::Escape($pattern)).Count -ne 1) {throw "Review stress adapter for $pattern"}
                $source = $source.Replace($pattern,$adapters[$file][$pattern])
            }
            $copy = Join-Path $target $file
            Set-Content -LiteralPath $copy -Encoding UTF8 -Value $source
            $skip += $file
            $extra += $copy
        }
        $extra += @('/define:DRIV_QUEUE_STRESS','visual-tests\QueueStress.cs')
    }
    $sources = @(Get-ChildItem -LiteralPath 'src' -File -Filter '*.cs' | Where-Object { $_.Name -notin $skip } | ForEach-Object {$_.FullName})
    $options = @('/nologo','/target:exe','/platform:x64','/optimize+','/warn:4','/codepage:65001',
        '/main:DriverScope.QueueInterfaceChecks',"/out:$target\QueueInterfaceChecks.exe",
        '/r:System.Management.dll','/r:Microsoft.CSharp.dll','/r:System.Xaml.dll','/r:System.Web.Extensions.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Net.Http.dll','/r:System.Xml.Linq.dll',
        "/r:$framework\WPF\PresentationFramework.dll","/r:$framework\WPF\PresentationCore.dll","/r:$framework\WPF\WindowsBase.dll",
        "/r:$framework\WPF\UIAutomationTypes.dll","/r:$framework\WPF\UIAutomationProvider.dll",
        '/resource:src\Theme.xaml,Theme.xaml','/resource:src\Main.xaml,Main.xaml','/resource:src\Backups.xaml,Backups.xaml','/resource:src\SetupCenter.xaml,SetupCenter.xaml','/resource:src\driv.ico,driv.ico',
        '/win32manifest:src\app.manifest',$generated,'visual-tests\QueueInterfaceChecks.cs')
    & "$framework\csc.exe" @options @sources @extra
    if ($LASTEXITCODE -ne 0) {throw 'Queue UI build failed.'}
    Set-Location -LiteralPath $target
    & "$target\QueueInterfaceChecks.exe" | Tee-Object -FilePath 'checks.txt'
    if ($LASTEXITCODE -ne 0) {throw 'Queue UI checks failed.'}
    "Results in $target"
} finally { Pop-Location }
