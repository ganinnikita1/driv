[CmdletBinding()]
param(
    [string]$OutputDirectory = (Join-Path ([System.IO.Path]::GetTempPath()) 'driv-lock-checks'),
    [ValidateRange(1,20)][int]$Rounds = 1
)
$ErrorActionPreference = 'Stop'
if (-not [Environment]::Is64BitOperatingSystem) {
    throw 'Both x86 and x64 processes are required. Run on 64-bit Windows.'
}
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$root = Split-Path -Parent $PSScriptRoot
$engine = Get-Content -LiteralPath (Join-Path $root 'src\Drivers\QueueEngine.cs') -Raw -Encoding UTF8
# Only compile InstallationLock. Refuse to run if its declaration or the literal changes.
$match = [regex]::Matches($engine,'(?ms)^    internal sealed class InstallationLock : IDisposable\s*\{.*?^    \}')
$liveName = '@"Global\DriverScope.Installer.3"'
if ($match.Count -ne 1 -or [regex]::Matches($match[0].Value,[regex]::Escape($liveName)).Count -ne 1) {
    throw 'InstallationLock source changed. Check test isolation before running.'
}
$body = $match[0].Value.Replace($liveName,'LockProcesses.Name')
if ($body.Contains('Global\') -or -not $body.Contains('new Mutex(false,LockProcesses.Name)')) {
    throw 'Lock isolation check failed.'
}

$base = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$run = New-Item -ItemType Directory -Path (Join-Path $base ('run-' + [Guid]::NewGuid().ToString('N')))
$oldTemp = $env:TEMP
$oldTmp = $env:TMP
$oldKeep = $env:DRIVERSCOPE_KEEP_TEST_FILES
try {
    $env:DRIVERSCOPE_KEEP_TEST_FILES = '1'
    $env:TEMP = (New-Item -ItemType Directory -Path (Join-Path $run.FullName 'temp')).FullName
    $env:TMP = (New-Item -ItemType Directory -Path (Join-Path $run.FullName 'tmp')).FullName
    $lock = Join-Path $run.FullName 'InstallationLock.cs'
    $test = Join-Path $run.FullName 'LockProcesses.cs'
    Set-Content -LiteralPath $lock -Encoding UTF8 -Value ("using System; using System.Threading; namespace DriverScope {" + [Environment]::NewLine + $body + [Environment]::NewLine + "}")
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'core\LockProcesses.cs') -Destination $test
    Write-Output ("Retained test artifacts in " + $run.FullName)
    foreach ($arch in @('x86','x64')) {
        $exe = Join-Path $run.FullName ("lock-" + $arch + ".exe")
        & $csc /nologo /target:exe /define:DRIV_LOCK_TEST /codepage:65001 /optimize+ /warn:4 "/platform:$arch" "/out:$exe" $lock $test
        if ($LASTEXITCODE -ne 0) { throw "Compilation failed for $arch." }
    }
    & (Join-Path $run.FullName 'lock-x64.exe') $Rounds
    if ($LASTEXITCODE -ne 0) { throw "Lock checks failed. Exit code $LASTEXITCODE." }
}
finally {
    $env:TEMP = $oldTemp
    $env:TMP = $oldTmp
    $env:DRIVERSCOPE_KEEP_TEST_FILES = $oldKeep
}
