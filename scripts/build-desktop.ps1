param(
    [string]$Version = '0.4.4-desktop',
    [string]$Go = 'go',
    [string]$UpdatePublicKey = $env:NETMERGE_UPDATE_PUBLIC_KEY,
    [string]$OutputDirectory = 'dist\desktop',
    [switch]$FrameworkDependent,
    [switch]$SkipDriver,
    [switch]$SkipArchive
)
$ErrorActionPreference = 'Stop'
$repoDir = Split-Path -Parent $PSScriptRoot
Push-Location $repoDir
try {
    $output = if ([IO.Path]::IsPathRooted($OutputDirectory)) { $OutputDirectory } else { Join-Path $repoDir $OutputDirectory }
    New-Item -ItemType Directory -Path $output -Force | Out-Null
    & $Go build -trimpath -ldflags "-s -w -H=windowsgui -X main.version=$Version" -o (Join-Path $output 'net-merge.exe') ./cmd/net-merge
    if ($LASTEXITCODE -ne 0) { throw 'Go engine build failed' }
    $contained = if ($FrameworkDependent) { 'false' } else { 'true' }
    if ($UpdatePublicKey -and $UpdatePublicKey -notmatch '^[A-Za-z0-9+/]+={0,2}$') { throw 'UpdatePublicKey must be Base64 DER SPKI.' }
    dotnet publish desktop\NetMerge.Desktop -c Release -r win-x64 --self-contained $contained "-p:Version=$Version" "-p:NetMergeUpdatePublicKey=$UpdatePublicKey" -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o $output --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Desktop publish failed' }
    if (-not $SkipDriver) { & "$PSScriptRoot\fetch-wintun.ps1" -OutDir $output }
    Copy-Item -LiteralPath LICENSE,THIRD-PARTY-NOTICES.md -Destination $output -Force
    Copy-Item -LiteralPath docs\DESKTOP.md -Destination (Join-Path $output 'README-Desktop.md') -Force
    Copy-Item -LiteralPath docs\DESKTOP-VALIDATION.md -Destination $output -Force
    Copy-Item -LiteralPath docs\DESKTOP-UI.md -Destination $output -Force
    if (-not $FrameworkDependent) {
        $taskRuntime = Get-Content -Raw -LiteralPath 'desktop\NetMerge.Desktop\bin\Release\net9.0-windows\win-x64\NetMerge.Desktop.runtimeconfig.json' | ConvertFrom-Json
        $taskNuget = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
        foreach ($taskFramework in $taskRuntime.runtimeOptions.includedFrameworks) {
            $taskPackage = $taskFramework.name.ToLowerInvariant() + '.runtime.win-x64'
            $taskPackageDir = Join-Path (Join-Path $taskNuget $taskPackage) $taskFramework.version
            foreach ($taskNotice in @('LICENSE','LICENSE.TXT','THIRD-PARTY-NOTICES.TXT')) {
                $taskNoticePath = Join-Path $taskPackageDir $taskNotice
                if (Test-Path -LiteralPath $taskNoticePath) {
                    Copy-Item -LiteralPath $taskNoticePath -Destination (Join-Path $output ($taskFramework.name + '-' + $taskNotice)) -Force
                }
            }
        }
    }
    if (-not $SkipArchive) {
        $archive = Join-Path $repoDir "dist\net-merge-desktop-$Version-win-x64.zip"
        $taskReleaseFiles = Get-ChildItem -LiteralPath $output -File | Where-Object { $_.Extension -ne '.pdb' }
        Compress-Archive -LiteralPath $taskReleaseFiles.FullName -DestinationPath $archive -Force
        Write-Host "Desktop archive: $archive"
    }
    Write-Host "Run: $(Join-Path $output 'NetMerge.Desktop.exe')"
} finally { Pop-Location }
