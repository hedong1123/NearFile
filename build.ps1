#requires -Version 7.0
# Windows x64 + JDK 17. SDKs are isolated to this checkout.
param([switch]$InitializeSigningKey)
$ErrorActionPreference = 'Stop'

function Save-ToolArchive($Url, $Zip, $Sha256, [long]$Size) {
    if ((Test-Path -LiteralPath $Zip) -and (Get-FileHash $Zip).Hash -eq $Sha256) {
        Write-Host "Using verified cache: $Zip"
        return
    }

    # Pin the byte count alongside the digest so no HEAD request is needed.
    $partial = "$Zip.partial"
    $chunkSize = 2MB
    $parts = for ($start = 0L; $start -lt $Size; $start += $chunkSize) {
        $end = [Math]::Min($start + $chunkSize, $Size) - 1
        [pscustomobject]@{
            Path = "$Zip.$Sha256.$start.part"
            Range = "$start-$end"
            Length = $end - $start + 1
        }
    }
    Write-Host "Downloading $Zip in $($parts.Count) parts"
    $failed = $parts | ForEach-Object -ThrottleLimit 6 -Parallel {
        $part = $_
        if ((Test-Path -LiteralPath $part.Path) -and (Get-Item $part.Path).Length -eq $part.Length) { return }
        # A server ignoring Range must not send a full SDK for every part.
        & curl.exe -fsL --connect-timeout 15 --max-time 60 --retry 3 --retry-all-errors --remove-on-error `
            --range $part.Range --max-filesize $part.Length -o $part.Path $using:Url
        if ($LASTEXITCODE -ne 0 -or (Get-Item $part.Path -ErrorAction SilentlyContinue).Length -ne $part.Length) {
            $part.Range
        }
    }

    if (!$failed) {
        $output = [IO.File]::Create($partial)
        try {
            foreach ($part in $parts) {
                $inputFile = [IO.File]::OpenRead($part.Path)
                try { $inputFile.CopyTo($output) } finally { $inputFile.Dispose() }
            }
        } finally { $output.Dispose() }
        if ((Get-FileHash $partial).Hash -ne $Sha256) {
            Write-Warning "Part checksum mismatch for $Zip. Discarding invalid parts."
            Remove-Item -LiteralPath $parts.Path -Force
            $failed = $true
        }
    }
    if ($failed) {
        Write-Warning "Retrying $Zip as a single download."
        & curl.exe -fsSL --connect-timeout 15 --max-time 900 --retry 2 --retry-all-errors -o $partial $Url
        if ($LASTEXITCODE -ne 0) { throw "Download failed: $Url. Rerun build.ps1 to reuse completed parts." }
        if ((Get-FileHash $partial).Hash -ne $Sha256) { throw "SHA-256 mismatch: $Url" }
    }
    Move-Item -LiteralPath $partial -Destination $Zip -Force
    Remove-Item -LiteralPath $parts.Path -Force -ErrorAction SilentlyContinue
}

function Install-LocalTools($Name, $Url, $Sha256, $Check, $Size) {
    $target = "$PSScriptRoot\.tools\$Name"
    if (Test-Path "$target/$Check") { return }
    New-Item -ItemType Directory -Force $target | Out-Null
    Save-ToolArchive $Url "$target.zip" $Sha256 $Size
    & tar.exe -xf "$target.zip" -C $target
    if ($LASTEXITCODE -ne 0 -or !(Test-Path "$target/$Check")) { throw "Extraction failed: $Name" }
}

Push-Location $PSScriptRoot
try {
    Install-LocalTools sdk10 'https://dotnetcli.blob.core.windows.net/dotnet/Sdk/10.0.405/dotnet-sdk-10.0.405-win-x64.zip' 'D88229E853E254122027AF63A802D62BBC70E3E83779B1A7ADFEBB00DEF9C794' 'dotnet.exe' 303609984
    Install-LocalTools platform 'https://dl.google.com/android/repository/platform-35_r02.zip' '0988CACAD01B38A18A47BAC14A0695F246BC76C1B06C0EEB8EB0DC825AB0C8E0' 'android-35/android.jar' 64273788
    Install-LocalTools build 'https://dl.google.com/android/repository/build-tools_r35_windows.zip' '5753C679A1B90BCF6FBC9945A2CE39DFB9E74F1DF0831A1E1866AE5B594326F0' 'android-15/aapt2.exe' 59878107
    & ./android/build.ps1 -InitializeSigningKey:$InitializeSigningKey
    & ./desktop/build.ps1 -DotnetRoot "$PSScriptRoot\.tools\sdk10"
    & ./.tools/sdk10/dotnet.exe run --project tests
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }
    & tar.exe -a -cf dist/NearFile-win-x64.zip -C dist NearFile
    if ($LASTEXITCODE -ne 0) { throw 'ZIP packaging failed' }
} finally { Pop-Location }
