$ErrorActionPreference='Stop'
$root='C:\DSLab'
$bios='HKLM:\HARDWARE\DESCRIPTION\System\BIOS'
if((Get-ItemProperty $bios).SystemProductName -ne 'DriverScopeLab' -or
   (Get-ItemProperty $bios).SystemManufacturer -ne 'QEMU' -or
   (Get-Content "$root\vm-only.txt" -Raw).Trim() -ne 'DriverScope-QEMU-Lab-v1'){throw 'Guest only'}
$info=Get-Content "$root\AMD.verified.json" -Raw -Encoding UTF8 | ConvertFrom-Json
$pin=Join-Path $PSScriptRoot '..\live\ReleasePin.txt'
if(!(Test-Path -LiteralPath $pin)){ $pin=Join-Path $PSScriptRoot 'ReleasePin.txt' }
$identity=@(Get-Content -LiteralPath $pin -Encoding UTF8)
if($identity.Count -ne 2 -or $identity[1] -notmatch '^[A-F0-9]{64}$'){throw 'Malformed release pin.'}
$exe=Join-Path $root 'driv.exe'
$bytes=[IO.File]::ReadAllBytes($exe)
$hash=[Security.Cryptography.SHA256]::Create()
try { $actual=[BitConverter]::ToString($hash.ComputeHash($bytes)).Replace('-','') }
finally { $hash.Dispose() }
if($actual -ne $identity[1] -or $actual -ne $info.driverScopeSha256 -or $info.vendor -ne 'AMD' -or
   $info.signatureStatus -ne 'Valid' -or $info.driverScopeResult -ne 'PASS'){throw 'Unexpected driv.exe or package approval.'}
$app=[Reflection.Assembly]::Load($bytes)
if($app.GetName().Version.ToString() -ne $identity[0]){throw 'Wrong driv.exe version.'}
$method=$app.GetType('DriverScope.PackageDownload',$true).GetMethod('Verify')
for ($attempt=0;$attempt -lt 12;$attempt++){
    $disc=[System.IO.DriveInfo]::GetDrives() | Where-Object {$_.DriveType -eq 'CDRom' -and $_.IsReady -and $_.VolumeLabel -eq 'DSAMD'} | Select-Object -First 1
    if($disc){break}
    Start-Sleep -Seconds 2
}
if(!$disc){throw 'No read-only DSAMD CD'}
$path=[IO.Path]::Combine($disc.Name,'AMD.exe')
"Guest NAT verification only, driv $actual, AMD $($info.sha256)"
$params=[string[]]@('AMD', $path, [string]$info.sha256)
$signer=$method.Invoke($null, $params)
if($signer -ne $info.driverScopePublisher){throw 'Wrong actual signer'}
"PASS guest driv.Verify online AMD $signer no execution"
