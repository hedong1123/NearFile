param(
    [string]$Tools = "$PSScriptRoot\..\.tools\build\android-15",
    [string]$Platform = "$PSScriptRoot\..\.tools\platform\android-35",
    [string]$Keystore = "$PSScriptRoot\..\.tools\nearfile-debug.jks"
)
$ErrorActionPreference = 'Stop'
function Invoke-Checked {
    $Program, $rest = $args
    & $Program @rest
    if ($LASTEXITCODE -ne 0) { throw "$Program failed ($LASTEXITCODE)" }
}
Push-Location $PSScriptRoot
try {
    $output = Join-Path $PSScriptRoot "../dist/NearFile.apk"
    $jar = "$Platform\android.jar"
    $work = "build/$([Guid]::NewGuid().ToString('N'))"
    New-Item -ItemType Directory -Force "$work/classes","$work/dex",../dist,(Split-Path $Keystore) | Out-Null
    Invoke-Checked "$Tools\aapt2.exe" compile --dir res -o "$work/res.zip"
    Invoke-Checked "$Tools\aapt2.exe" link -o "$work/app.apk" -I $jar --manifest AndroidManifest.xml "$work/res.zip"
    $sources = Get-ChildItem -Path src -Filter *.java -Recurse | Select-Object -ExpandProperty FullName
    Invoke-Checked javac -encoding UTF-8 --release 8 -classpath $jar -d "$work/classes" @sources
    Invoke-Checked jar cf "$work/code.jar" -C "$work/classes" .
    Invoke-Checked java -cp "$Tools/lib/d8.jar" com.android.tools.r8.D8 --min-api 26 --lib $jar --output "$work/dex" "$work/code.jar"
    Invoke-Checked jar uf "$work/app.apk" -C "$work/dex" classes.dex
    Invoke-Checked "$Tools\zipalign.exe" -f -p 4 "$work/app.apk" "$work/aligned.apk"
    if (!(Test-Path $Keystore)) {
        Invoke-Checked keytool -genkeypair -keystore $Keystore -alias nearfile -storepass android -keypass android -dname "CN=NearFile Debug" -validity 10000 -keyalg RSA
    }
    Invoke-Checked java -jar "$Tools/lib/apksigner.jar" sign --ks $Keystore --ks-pass pass:android --out $output "$work/aligned.apk"
    Invoke-Checked java -jar "$Tools/lib/apksigner.jar" verify --verbose $output
} finally { Pop-Location }
