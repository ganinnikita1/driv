[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Platform -ne 'Win32NT' -or ![Environment]::Is64BitOperatingSystem -or
    ![Environment]::UserInteractive) {
    throw 'Run manually in an interactive Windows x64 session.'
}
$user = [Security.Principal.WindowsIdentity]::GetCurrent()
try {
    if (!$user.IsAuthenticated -or $user.IsSystem -or
        [Security.Principal.WindowsPrincipal]::new($user).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Run from a standard, non-elevated account.'
    }
} finally { $user.Dispose() }

$root = (Get-Item -LiteralPath "$PSScriptRoot\..\..").FullName
. (Join-Path $root 'build\Compiler.ps1')
$framework = Get-DrivFramework
$temp = Get-Item -LiteralPath ([IO.Path]::GetTempPath()) -Force
$drive = [IO.DriveInfo]::new($temp.Root.FullName)
if ($drive.DriveType -ne 'Fixed' -or $drive.DriveFormat -ne 'NTFS') { throw 'TEMP must be on local NTFS.' }
for ($part = $temp; $part; $part = $part.Parent) {
    if ($part.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Redirected TEMP directory.' }
}
$target = (New-Item -ItemType Directory -Path (Join-Path $temp.FullName ('driv-mt-' + [guid]::NewGuid().ToString('N')))).FullName
"Maintenance fixtures in $target"
foreach ($arch in 'x86','x64') {
    $dir = (New-Item -ItemType Directory -Path (Join-Path $target $arch)).FullName
    $common = @(Get-DrivBuildOptions -Platform $arch)
    $tests = Join-Path $PSScriptRoot 'maintenance'

    & "$framework\csc.exe" /target:exe /define:DRIV_CLEANUP_TEST /main:DriverScope.CleanupChecks "/out:$dir\CleanupButtonChecks.exe" @common "$tests\CleanupButtonChecks.cs"
    if ($LASTEXITCODE) { throw "Cleanup button build failed ($arch)." }
    & "$framework\csc.exe" /nologo /target:winexe /langversion:5 /codepage:65001 /r:System.Windows.Forms.dll /r:System.Drawing.dll "/platform:$arch" "/out:$dir\MemoryFixture.exe" "$tests\MemoryFixture.cs"
    if ($LASTEXITCODE) { throw "Child process build failed ($arch)." }
    & "$framework\csc.exe" /target:exe /main:ProcessActionChecks "/out:$dir\ProcessActionChecks.exe" @common "$tests\ProcessActionChecks.cs"
    if ($LASTEXITCODE) { throw "Process action build failed ($arch)." }

    & "$dir\CleanupButtonChecks.exe"
    if ($LASTEXITCODE) { throw "Cleanup button checks failed ($arch)." }
    & "$dir\ProcessActionChecks.exe"
    if ($LASTEXITCODE) { throw "Process action checks failed ($arch)." }
}
