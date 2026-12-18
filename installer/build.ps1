# Run build.cmd first or supply the tested GUI executable.
param(
    [Parameter(Mandatory=$true)][string]$Compiler,
    [Parameter(Mandatory=$true)][string]$WinFspMsi,
    [string]$Gui="$PSScriptRoot\..\WinHFSPlus.exe",
    [string]$Output="$PSScriptRoot\..\bin",
    [switch]$TestOnly
)
$ErrorActionPreference='Stop'
$msi=(Resolve-Path -LiteralPath $WinFspMsi).Path
$compilerPath=(Resolve-Path -LiteralPath $Compiler).Path
$hash='36ce01f9eedbbe6842b7fb4bedc79d7d4f71983e8aceb6877b46a07b331c7e19'
if((Get-FileHash -LiteralPath $msi).Hash -ne $hash){throw 'Expected official winfsp-2.2.26323.msi'}
$signature=Get-AuthenticodeSignature -LiteralPath $msi
if($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notlike 'CN=NAVIMATICS LLC,*'){
    throw 'WinFsp signature check failed'
}
$base='WinHFSPlus-0.14-preview'
$outDir=[IO.Directory]::CreateDirectory($Output).FullName
$app=Join-Path $outDir $base
if(Test-Path -LiteralPath $app){throw 'Use a fresh output directory.'}
[void][IO.Directory]::CreateDirectory($app)
Copy-Item -LiteralPath $Gui -Destination "$app\WinHFSPlus.exe"
Copy-Item -LiteralPath "$PSScriptRoot\README.txt","$PSScriptRoot\..\LICENSE","$PSScriptRoot\..\Mac-metadata.md","$PSScriptRoot\..\vendor\License.txt" -Destination $app
$options=@('/V3','/WX',"/DAPP=$app","/DMSI=$msi")
$setup="$outDir\$base-Setup-x64.exe"
if($TestOnly){$options+='/DTEST_ONLY';$setup="$outDir\SmokeTest.exe"}
& $compilerPath @options "/DOUTPUT=$setup" "$PSScriptRoot\WinHFSPlus.nsi"
if($LASTEXITCODE -ne 0){throw 'NSIS build failed'}
if(!$TestOnly){Compress-Archive -LiteralPath $app -DestinationPath "$outDir\$base.zip"}
Get-FileHash -LiteralPath $setup
