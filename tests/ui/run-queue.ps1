[CmdletBinding()]
param([string]$OutputDirectory = (Join-Path $env:TEMP ('driv-queue-' + [guid]::NewGuid().ToString('N'))),
      [switch]$Stress)
$ErrorActionPreference = 'Stop'
$root = (Get-Item -LiteralPath "$PSScriptRoot\..\..").FullName
$target = (New-Item -ItemType Directory -Path $OutputDirectory -ErrorAction Stop).FullName
. (Join-Path $root 'build\Compiler.ps1')
$framework = Get-DrivFramework
Push-Location -LiteralPath $root
try {
    # Keep the application unchanged. Substitute the native dialog host in a
    # generated test copy, and fail closed at the elevation boundary.
    $queue = Get-Content -LiteralPath 'src\UI\QueueView.cs' -Raw -Encoding UTF8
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
    $skip = @('UI\QueueView.cs')
    $extra = @()
    if ($Stress) {
        # Leave the click, busy state, scanner orchestration, review and planning logic intact.
        # Replace the actual system queries in the test copy before the compiler sees it.
        $adapters = @{
            'UI\Dashboard.cs' = [ordered]@{
                'localQuery.Run(Inventory.Read,' = 'localQuery.Run(QueueFixtures.Inventory,'
                'WindowsUpdates.Search(null)' = 'QueueFixtures.Windows()'
                'TimeSpan.FromMinutes(20)' = 'QueueFixtures.UpdateLimit'
                'Details.Package(Window, selected, false)' = 'QueueFixtures.Details(selected)'
            }
            'App\Program.cs' = [ordered]@{
                'try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }' = 'try { QueueFixtures.Link(url); }'
            }
            'UI\Vendors.cs' = [ordered]@{
                'CatalogSearch.Collect(snapshot,component)' = 'QueueFixtures.Catalog(snapshot,component)'
                'TimeSpan.FromMinutes(20)' = 'QueueFixtures.CatalogLimit'
            }
        }
        foreach ($file in $adapters.Keys) {
            $source = Get-Content -LiteralPath (Join-Path 'src' $file) -Raw -Encoding UTF8
            foreach ($pattern in $adapters[$file].Keys) {
                if ([regex]::Matches($source,[regex]::Escape($pattern)).Count -ne 1) {throw "Review stress adapter for $pattern"}
                $source = $source.Replace($pattern,$adapters[$file][$pattern])
            }
            $copy = Join-Path $target (Split-Path -Leaf $file)
            Set-Content -LiteralPath $copy -Encoding UTF8 -Value $source
            $skip += $file
            $extra += $copy
        }
        $extra += @('/define:DRIV_QUEUE_STRESS','tests\ui\QueueStress.cs')
    }
    $common = @(Get-DrivBuildOptions -Platform x64 -Omit $skip -Automation UIAutomationTypes,UIAutomationProvider)
    $options = @('/main:DriverScope.QueueInterfaceChecks',"/out:$target\QueueInterfaceChecks.exe",
        $generated,'tests\ui\QueueInterfaceChecks.cs')
    & "$framework\csc.exe" /target:exe @options @common @extra
    if ($LASTEXITCODE -ne 0) {throw 'Queue UI build failed.'}
    Set-Location -LiteralPath $target
    & "$target\QueueInterfaceChecks.exe" | Tee-Object -FilePath 'checks.txt'
    if ($LASTEXITCODE -ne 0) {throw 'Queue UI checks failed.'}
    "Results in $target"
} finally { Pop-Location }
