param(
    [string]$Version = '0.4.2',
    [string]$DesktopDirectory = 'dist\desktop',
    [string]$ISCC = $env:ISCC
)
$ErrorActionPreference = 'Stop'
$repoDirectory = Split-Path -Parent $PSScriptRoot
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Version must look like 1.2.3' }
if (-not $ISCC) { $ISCC = (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source }
if (-not $ISCC) {
    foreach ($compilerPath in @('.tools\inno-portable\ISCC.exe','C:\Program Files (x86)\Inno Setup 6\ISCC.exe','C:\Program Files\Inno Setup 7\ISCC.exe')) {
        $candidate = if ([IO.Path]::IsPathRooted($compilerPath)) { $compilerPath } else { Join-Path $repoDirectory $compilerPath }
        if (Test-Path -LiteralPath $candidate) { $ISCC = $candidate; break }
    }
}
if (-not $ISCC) { throw 'Inno Setup compiler not found. Set -ISCC to ISCC.exe.' }
$desktopPath = if ([IO.Path]::IsPathRooted($DesktopDirectory)) { $DesktopDirectory } else { Join-Path $repoDirectory $DesktopDirectory }
foreach ($name in @('NetMerge.Desktop.exe','net-merge.exe','wintun.dll','LICENSE')) {
    if (-not (Test-Path -LiteralPath (Join-Path $desktopPath $name))) { throw "Missing payload: $name. Run build-desktop.ps1 first." }
}
& $ISCC "/DVersion=$Version" "/DDesktopDir=$desktopPath" (Join-Path $repoDirectory 'installer\net-merge-desktop.iss')
if ($LASTEXITCODE -ne 0) { throw 'Desktop installer build failed' }
Write-Host "Installer: $(Join-Path $repoDirectory "dist\net-merge-desktop-setup-$Version-win-x64.exe")"
