param([string]$DotnetRoot = (Split-Path (Get-Command dotnet.exe).Source))
$ErrorActionPreference = 'Stop'
$target = Join-Path $PSScriptRoot '..\dist\NearFile'
$dotnet = Join-Path $DotnetRoot 'dotnet.exe'
& $dotnet publish "$PSScriptRoot/NearFile.csproj" -c Release -o $target --self-contained false -p:DebugType=None
if ($LASTEXITCODE -ne 0) { throw 'Windows build failed' }

# Keep the runtime app-local, so this folder also works on PCs without a .NET installation.
foreach ($component in 'host\fxr','shared\Microsoft.WindowsDesktop.App','shared\Microsoft.NETCore.App') {
    $source = Get-ChildItem "$DotnetRoot\$component" -Directory -Filter '10.0.*' |
        Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
    if (!$source) { throw "Missing runtime component: $component" }
    $folder = New-Item -ItemType Directory -Path "$target\runtime\$component" -Force
    Copy-Item -LiteralPath $source.FullName -Destination $folder.FullName -Recurse -Force
}
Copy-Item -Path "$DotnetRoot\LICENSE.txt","$DotnetRoot\ThirdPartyNotices.txt" -Destination "$target\runtime"
Write-Output "$target\NearFile.exe"
