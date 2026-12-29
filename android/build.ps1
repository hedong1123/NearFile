param(
    [string]$Tools = "$PSScriptRoot\..\.tools\build\android-15",
    [string]$Platform = "$PSScriptRoot\..\.tools\platform\android-35",
    [string]$Keystore = $env:NEARFILE_KEYSTORE,
    [switch]$InitializeSigningKey
)
$ErrorActionPreference = 'Stop'
function Invoke-Checked {
    $Program, $rest = $args
    & $Program @rest
    if ($LASTEXITCODE -ne 0) { throw "$Program failed ($LASTEXITCODE)" }
}
function Get-ApkSignerDigest($Apk) {
    $info = & java -jar "$Tools/lib/apksigner.jar" verify --print-certs $Apk
    if ($LASTEXITCODE -ne 0 -or ($info -join "`n") -notmatch 'Signer #1 certificate SHA-256 digest: ([a-fA-F0-9]{64})') {
        throw "Cannot verify signing certificate: $Apk"
    }
    return $Matches[1]
}

$legacy = "$PSScriptRoot\..\.tools\nearfile-debug.jks"
$defaultKey = Join-Path $env:LOCALAPPDATA 'NearFile\Signing\nearfile-debug.jks'
$useDefault = !$Keystore
if ($useDefault) {
    $Keystore = $defaultKey
    if (Test-Path -LiteralPath $legacy) {
        if (!(Test-Path -LiteralPath $defaultKey)) {
            New-Item -ItemType Directory -Force (Split-Path $defaultKey) | Out-Null
            [IO.File]::Copy($legacy, $defaultKey, $false)
        } elseif ((Get-FileHash $legacy).Hash -ne (Get-FileHash $defaultKey).Hash) {
            throw "Different key stores found in .tools and $defaultKey. Set NEARFILE_KEYSTORE to the original signing key."
        }
    }
}
$Keystore = [IO.Path]::GetFullPath($Keystore, $PWD.Path)
if (!(Test-Path -LiteralPath $Keystore -PathType Leaf)) {
    if (!$useDefault -or !$InitializeSigningKey -or (Test-Path "$PSScriptRoot/../dist/NearFile.apk")) {
        throw "Restore the original signing key at $Keystore or set NEARFILE_KEYSTORE. Only for a first build without an existing APK, use -InitializeSigningKey."
    }
    New-Item -ItemType Directory -Force (Split-Path $Keystore) | Out-Null
    Invoke-Checked keytool -genkeypair -keystore $Keystore -alias nearfile -storepass android -keypass android -dname "CN=NearFile Debug" -validity 10000 -keyalg RSA
}
Push-Location $PSScriptRoot
try {
    $output = Join-Path $PSScriptRoot "../dist/NearFile.apk"
    $jar = "$Platform\android.jar"
    $work = "build/$([Guid]::NewGuid().ToString('N'))"
    New-Item -ItemType Directory -Force "$work/classes","$work/dex",../dist | Out-Null
    Invoke-Checked "$Tools\aapt2.exe" compile --dir res -o "$work/res.zip"
    Invoke-Checked "$Tools\aapt2.exe" link -o "$work/app.apk" -I $jar --manifest AndroidManifest.xml "$work/res.zip"
    $sources = Get-ChildItem -Path src -Filter *.java -Recurse | Select-Object -ExpandProperty FullName
    Invoke-Checked javac -encoding UTF-8 --release 8 -classpath $jar -d "$work/classes" @sources
    Invoke-Checked jar cf "$work/code.jar" -C "$work/classes" .
    Invoke-Checked java -cp "$Tools/lib/d8.jar" com.android.tools.r8.D8 --min-api 26 --lib $jar --output "$work/dex" "$work/code.jar"
    Invoke-Checked jar uf "$work/app.apk" -C "$work/dex" classes.dex
    Invoke-Checked "$Tools\zipalign.exe" -f -p 4 "$work/app.apk" "$work/aligned.apk"
    $signed = "$work/NearFile.apk"
    Invoke-Checked java -jar "$Tools/lib/apksigner.jar" sign --ks $Keystore --ks-pass pass:android --out $signed "$work/aligned.apk"
    $digest = Get-ApkSignerDigest $signed
    if ((Test-Path $output) -and (Get-ApkSignerDigest $output) -ne $digest) {
        throw "Signing certificate changed. Existing APK preserved. Restore its original key or archive the unrelated APK before rebuilding."
    }
    Move-Item -LiteralPath $signed -Destination $output -Force
    Move-Item -LiteralPath "$signed.idsig" -Destination "$output.idsig" -Force
    Write-Host "APK signer SHA-256: $digest"
} finally { Pop-Location }
