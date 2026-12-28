[CmdletBinding()]
param([switch]$Test,[switch]$Stress,[switch]$StorageTest,[switch]$CleanupTest)
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path -LiteralPath "$framework\csc.exe")) {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
}
Push-Location -LiteralPath $PSScriptRoot
try {
    $options = @('/nologo','/platform:anycpu','/optimize+','/warn:4','/codepage:65001',
        '/r:System.Management.dll','/r:Microsoft.CSharp.dll','/r:System.Xaml.dll','/r:System.Web.Extensions.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Net.Http.dll','/r:System.Xml.Linq.dll',
        "/r:$framework\WPF\PresentationFramework.dll","/r:$framework\WPF\PresentationCore.dll","/r:$framework\WPF\WindowsBase.dll",
        '/resource:src\Theme.xaml,Theme.xaml','/resource:src\Main.xaml,Main.xaml','/resource:src\Backups.xaml,Backups.xaml','/resource:src\SetupCenter.xaml,SetupCenter.xaml','/resource:src\driv.ico,driv.ico',
        '/win32icon:src\driv.ico','/win32manifest:src\app.manifest','src\*.cs')
    if ($CleanupTest) {
        if ($Test -or $Stress -or $StorageTest) { throw 'Run -CleanupTest separately.' }
        # The test symbol binds every cleanup operation to a fresh synthetic profile.
        # Compile only the disk code. There is no interactive application entry point.
        foreach ($arch in $(if ([Environment]::Is64BitOperatingSystem) {'x86','x64'} else {'x86'})) {
            $testExe = Join-Path ([System.IO.Path]::GetTempPath()) ("CleanupCheck-" + [Guid]::NewGuid().ToString("N") + ".exe")
            & "$framework\csc.exe" /nologo /target:exe /define:DRIV_CLEANUP_TEST /main:DriverScope.CleanupChecks "/platform:$arch" /optimize+ /warn:4 /codepage:65001 "/out:$testExe" 'src\DiskReview.cs' 'src\DiskCleanup.cs' 'tests\CleanupChecks.cs'
            if ($LASTEXITCODE -ne 0) { throw 'Cleanup test build failed.' }
            & $testExe
            if ($LASTEXITCODE -ne 0) { throw 'Cleanup tests failed.' }
        }
    } elseif ($StorageTest) {
        if ($Test -or $Stress) { throw 'Run -StorageTest separately.' }
        $testExe = Join-Path ([System.IO.Path]::GetTempPath()) ("StorageCheck-" + [Guid]::NewGuid().ToString("N") + ".exe")
        & "$framework\csc.exe" /target:exe /define:DRIV_STORAGE_TEST /main:DriverScope.StorageFaultChecks "/out:$testExe" @options 'tests\StorageFaultChecks.cs'
        if ($LASTEXITCODE -ne 0) { throw 'Storage test build failed.' }
        & $testExe
        if ($LASTEXITCODE -ne 0) { throw 'Storage tests failed.' }
    } elseif ($Test -or $Stress) {
        if ($Stress) { $options += '/define:DRIV_STRESS' }
        $testExe = Join-Path ([System.IO.Path]::GetTempPath()) ("drivCheck-" + [Guid]::NewGuid().ToString("N") + ".exe")
        & "$framework\csc.exe" /target:exe /main:DriverScope.Checks "/out:$testExe" @options 'tests\*.cs'
        if ($LASTEXITCODE -ne 0) { throw 'Test build failed.' }
        try {
            & $testExe
            if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
        } finally {
            if ($env:DRIVERSCOPE_KEEP_TEST_FILES -ne '1') { Remove-Item -LiteralPath $testExe -ErrorAction SilentlyContinue }
        }
    } else {
        & "$framework\csc.exe" /target:winexe /out:driv.exe @options
        if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
        Get-Item -LiteralPath .\driv.exe
    }
} finally { Pop-Location }
