# Windows x64 + JDK 17. SDKs are isolated to this checkout.
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    function Install-LocalTools($Name, $Url, $Sha256, $Check) {
        if (Test-Path ".tools/$Name/$Check") { return }
        New-Item -ItemType Directory -Force ".tools/$Name" | Out-Null
        $zip = ".tools/$Name.zip"
        & curl.exe -fSL --retry 2 -o $zip $Url
        if ($LASTEXITCODE -ne 0 -or (Get-FileHash $zip).Hash -ne $Sha256) {
            throw "Download or checksum failed: $Name"
        }
        & tar.exe -xf $zip -C ".tools/$Name"
        if ($LASTEXITCODE -ne 0) { throw "Extraction failed: $Name" }
    }
    Install-LocalTools sdk10 'https://dotnetcli.blob.core.windows.net/dotnet/Sdk/10.0.405/dotnet-sdk-10.0.405-win-x64.zip' 'D88229E853E254122027AF63A802D62BBC70E3E83779B1A7ADFEBB00DEF9C794' 'dotnet.exe'
    Install-LocalTools platform 'https://dl.google.com/android/repository/platform-35_r02.zip' '0988CACAD01B38A18A47BAC14A0695F246BC76C1B06C0EEB8EB0DC825AB0C8E0' 'android-35/android.jar'
    Install-LocalTools build 'https://dl.google.com/android/repository/build-tools_r35_windows.zip' '5753C679A1B90BCF6FBC9945A2CE39DFB9E74F1DF0831A1E1866AE5B594326F0' 'android-15/aapt2.exe'
    & ./android/build.ps1
    & ./desktop/build.ps1 -DotnetRoot "$PSScriptRoot\.tools\sdk10"
    & ./.tools/sdk10/dotnet.exe run --project tests
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }
    & tar.exe -a -cf dist/NearFile-win-x64.zip -C dist NearFile
    if ($LASTEXITCODE -ne 0) { throw 'ZIP packaging failed' }
} finally { Pop-Location }
