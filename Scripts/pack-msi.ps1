$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$build = Join-Path $root "Build"
$release = Join-Path $build "Release"
$package = Join-Path $build "Package"
$installer = Join-Path $root "QuickLook.Installer"

function Fail([string]$message) {
    Write-Host $message -ForegroundColor Red
    exit 1
}

if (-not (Test-Path (Join-Path $release "QuickLook.exe"))) {
    Fail "Build\Release\QuickLook.exe was not found. Build the Release configuration first."
}

$vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
if (-not (Test-Path $vswhere)) {
    Fail "vswhere.exe was not found."
}
$msbuild = & $vswhere -latest -requires Microsoft.Component.MSBuild -find "MSBuild\**\Bin\MSBuild.exe" | Select-Object -First 1
if (-not $msbuild) {
    Fail "MSBuild.exe was not found."
}

$wixRoot = $env:WIX
if ([string]::IsNullOrWhiteSpace($wixRoot)) {
    $wixRoot = Join-Path ${env:ProgramFiles(x86)} "WiX Toolset v3.14\"
}
$heat = Join-Path $wixRoot "bin\heat.exe"
if (-not (Test-Path $heat)) {
    Fail "heat.exe was not found: $heat"
}

Write-Host "Staging Build\Package"
if (Test-Path $package) {
    Remove-Item $package -Recurse -Force
}
& robocopy $release $package *.* /e /njh /njs /ndl /nfl /nc /ns /np /xf *.pdb *.obj *.ipdb *.iobj *.exp *.lib *.ilk *.xml
if ($LASTEXITCODE -ge 8) {
    Fail "Failed to copy Build\Release to Build\Package."
}

Write-Host "Harvesting installer components"
$components = Join-Path $installer "C_QuickLookComponents.wxs"
& $heat dir $package -dr INSTALLFOLDER -cg QuickLookComponents -gg -g1 -sf -srd -sreg -var "var.PackageDir" -out $components
if ($LASTEXITCODE -ne 0) {
    Fail "heat failed."
}

Write-Host "Building MSI"
$solutionDir = $root.TrimEnd("\") + "\"
& $msbuild (Join-Path $installer "QuickLook.Installer.wixproj") /m /nologo /v:m `
    /p:Configuration=Release `
    /p:Platform=x86 `
    "/p:SolutionDir=$solutionDir" `
    "/p:PreBuildEvent=" `
    "/p:PostBuildEvent="
if ($LASTEXITCODE -ne 0) {
    Fail "MSI build failed."
}

Set-Location $PSScriptRoot
powershell -ExecutionPolicy Bypass -File ".\rename-msi.ps1"
if ($LASTEXITCODE -ne 0) {
    Fail "rename-msi.ps1 failed."
}
powershell -ExecutionPolicy Bypass -File ".\pack-zip.ps1"
if ($LASTEXITCODE -ne 0) {
    Fail "pack-zip.ps1 failed."
}

Write-Host "MSI created"
