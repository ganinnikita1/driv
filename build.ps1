[CmdletBinding()]
param([switch]$Test,[switch]$Stress,[switch]$StorageTest,[switch]$CleanupTest)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'build\Compiler.ps1')
$framework = Get-DrivFramework
Push-Location -LiteralPath $PSScriptRoot
try {
    if (!$CleanupTest) { $options = @(Get-DrivBuildOptions) }
    if ($CleanupTest) {
        if ($Test -or $Stress -or $StorageTest) { throw 'Run -CleanupTest separately.' }
        # The test symbol binds every cleanup operation to a fresh synthetic profile.
        # Compile only the disk code. There is no interactive application entry point.
        foreach ($arch in $(if ([Environment]::Is64BitOperatingSystem) {'x86','x64'} else {'x86'})) {
            $testExe = Join-Path ([System.IO.Path]::GetTempPath()) ("CleanupCheck-" + [Guid]::NewGuid().ToString("N") + ".exe")
            & "$framework\csc.exe" /nologo /target:exe /define:DRIV_CLEANUP_TEST /main:DriverScope.CleanupChecks "/platform:$arch" /optimize+ /warn:4 /codepage:65001 "/out:$testExe" 'src\Maintenance\DiskReview.cs' 'src\Maintenance\DiskCleanup.cs' 'tests\core\CleanupChecks.cs'
            if ($LASTEXITCODE -ne 0) { throw 'Cleanup test build failed.' }
            & $testExe
            if ($LASTEXITCODE -ne 0) { throw 'Cleanup tests failed.' }
        }
    } elseif ($StorageTest) {
        if ($Test -or $Stress) { throw 'Run -StorageTest separately.' }
        $testExe = Join-Path ([System.IO.Path]::GetTempPath()) ("StorageCheck-" + [Guid]::NewGuid().ToString("N") + ".exe")
        & "$framework\csc.exe" /target:exe /define:DRIV_STORAGE_TEST /main:DriverScope.StorageFaultChecks "/out:$testExe" @options 'tests\core\StorageFaultChecks.cs'
        if ($LASTEXITCODE -ne 0) { throw 'Storage test build failed.' }
        & $testExe
        if ($LASTEXITCODE -ne 0) { throw 'Storage tests failed.' }
    } elseif ($Test -or $Stress) {
        if ($Stress) { $options += '/define:DRIV_STRESS' }
        $testExe = Join-Path ([System.IO.Path]::GetTempPath()) ("drivCheck-" + [Guid]::NewGuid().ToString("N") + ".exe")
        & "$framework\csc.exe" /target:exe /main:DriverScope.Checks "/out:$testExe" @options 'tests\core\*.cs'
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
        $app = Get-Item -LiteralPath .\driv.exe
        $manifest = [xml](Get-Content -LiteralPath 'src\app.manifest' -Raw -Encoding UTF8)
        if ($app.VersionInfo.FileVersion -ne $manifest.assembly.assemblyIdentity.version) {
            throw 'The manifest and BuildInfo.cs must specify the same version.'
        }
        $app
    }
} finally { Pop-Location }
