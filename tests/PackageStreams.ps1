[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$Packages)
$ErrorActionPreference='Stop'
# Local read-only fixtures. Hash the bytes sent to a null sink in both transfer
# modes, using the release assembly itself. No installers or web requests.
$root=(Get-Item -LiteralPath "$PSScriptRoot\..").FullName
$release=(Resolve-Path -LiteralPath "$root\driv.exe").Path
$app=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes($release))
$method=$app.GetType('DriverScope.PackageDownload',$true).GetMethod('CopyBody',[Reflection.BindingFlags]'Static,NonPublic')
$processed=0L
foreach ($brand in 'AMD','NVIDIA') {
    $meta=Get-Content -LiteralPath "$PSScriptRoot\win11\packages\$brand.verified.json" -Raw -Encoding UTF8|ConvertFrom-Json
    $path=(Resolve-Path -LiteralPath "$Packages\$brand.exe").Path
    foreach($known in $true,$false) {
        $from=[IO.File]::OpenRead($path)
        $sha=[Security.Cryptography.SHA256]::Create()
        $sink=[Security.Cryptography.CryptoStream]::new([IO.Stream]::Null,$sha,[Security.Cryptography.CryptoStreamMode]::Write)
        try{
            [long]$length=$from.Length
            [long]$header=if($known){$length}else{-1}
            $state=@{last=-1L;full=0;events=0}
            $callback=[Action[long,long]] {
                param([long]$amount,[long]$total)
                if($total -ne $header -or $amount -le $state.last -or $amount -gt $length -or ($state.events -eq 0 -and $amount -ne 0)){throw "Invalid progress $amount $total"}
                $state.last=$amount
                if($amount -eq $length){$state.full++}
                $state.events++
            }
            $null=$method.Invoke($null,[object[]]@($from,$sink,$header,$callback,[Threading.CancellationToken]::None,$null))
            $sink.FlushFinalBlock()
            $hash=[BitConverter]::ToString($sha.Hash).Replace('-','')
            if($hash -ne $meta.sha256 -or $state.full -ne 1 -or $from.Position -ne $length){throw "Mismatch $brand"}
            "PASS $brand knownLength=$known bytes=$length progress=$($state.events) complete=$($state.full) sha256=$hash"
            $processed+=$length
        }finally{$sink.Dispose();$from.Dispose();$sha.Dispose()}
    }
}
"PASS CopyBody bytes=$processed release=$($app.GetName().Version) sha256=$((Get-FileHash $release).Hash), no installer executed"
