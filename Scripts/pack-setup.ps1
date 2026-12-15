function ThrowAndPause([string]$message) {
    Write-Host $message -ForegroundColor Red
    # Skip interactive pause in CI / non-interactive shells
    if (-not ($env:CI -or $env:GITHUB_ACTIONS -or [Console]::IsInputRedirected)) {
        Write-Host "Press any key to exit..."
        [void][System.Console]::ReadKey($true)
    }
    throw $message
}

$version = git describe --always --tags --exclude latest
if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($version)) {
    ThrowAndPause "Failed to read the version from git describe."
}

# NuGet global packages folder
$globalPackages = (dotnet nuget locals global-packages --list) -split ":\s*", 2 | Select-Object -Last 1
$globalPackages = "$globalPackages".Trim()

# MicaSetup.Tools paths
$micaVersion = "2.6.3"
$micaToolsDir = Join-Path $globalPackages "micasetup.tools\$micaVersion\build"
$sevenZip = Join-Path $micaToolsDir "bin\7z.exe"
$exePath = Join-Path $micaToolsDir "makemica.exe"
$templateZip = Join-Path $micaToolsDir "template\default.7z"

if (-not (Test-Path $sevenZip)) {
    ThrowAndPause "7z.exe was not found: $sevenZip"
}
if (-not (Test-Path $exePath)) {
    ThrowAndPause "makemica.exe was not found: $exePath"
}
if (-not (Test-Path $templateZip)) {
    ThrowAndPause "MicaSetup template was not found: $templateZip"
}

# =========================
# Pack the application
# =========================
Write-Host "Packing application"
Write-Host ("Packing started {0:yyyy.MM.dd HH:mm:ss}" -f (Get-Date))

Set-Location (Join-Path $PSScriptRoot "..\Build")

if (-not (Test-Path ".\Package")) {
    ThrowAndPause "Build\Package was not found. Run pack-msi.ps1 first."
}

Write-Host "Removing old 7z package"
Remove-Item ".\Package.7z" -Force -ErrorAction SilentlyContinue
Remove-Item ".\Package\QuickLook.WoW64HookHelper.exe" -Force -ErrorAction SilentlyContinue

Write-Host "Creating 7z package"
& $sevenZip a ".\Package.7z" ".\Package\*" -t7z -mx=9 -ms=on -m0=lzma2 -mf=BCJ2 -r -y

if ($LASTEXITCODE -ne 0) {
    ThrowAndPause "7z packaging failed."
}

# =========================
# Build the installer
# =========================
Write-Host "Building installer"

Write-Host "Removing old installer"
Remove-Item ".\QuickLook.exe" -Force -ErrorAction SilentlyContinue
Remove-Item ".\QuickLook-$version.exe" -Force -ErrorAction SilentlyContinue

# Work around a MicaSetup.Tools 2.6.2/2.6.3 template bug where Languages.props
# unconditionally includes Resources\Licenses\license.*.txt even after makemica
# replaces them with a single license.txt for custom LicenseFile builds.
$patchWorkDir = Join-Path ([System.IO.Path]::GetTempPath()) ("quicklook-mica-" + [System.Guid]::NewGuid().ToString("N"))
$patchedConfigPath = Join-Path (Get-Location) "micasetup.patched.json"
$configToUse = "micasetup.json"
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)

try {
    New-Item -ItemType Directory -Path $patchWorkDir -Force | Out-Null
    $patchedTemplateZip = Join-Path $patchWorkDir "default.7z"
    Copy-Item $templateZip $patchedTemplateZip -Force

    & $sevenZip e -y "-o$patchWorkDir" $patchedTemplateZip "Languages.props" | Out-Null
    $languagesPropsPath = Join-Path $patchWorkDir "Languages.props"

    if ($LASTEXITCODE -eq 0 -and (Test-Path $languagesPropsPath)) {
        $propsContent = [System.IO.File]::ReadAllText($languagesPropsPath)
        $patchedPropsContent = $propsContent `
            -replace '<Resource Include="Resources\\Licenses\\license\.en\.txt"\s*/>', '<Resource Include="Resources\Licenses\license.en.txt" Condition="Exists(''Resources\Licenses\license.en.txt'')" />' `
            -replace '<Resource Include="@\(_MicaSupportLanguageExtra->''Resources\\Licenses\\license\.%\(Identity\)\.txt''\)"\s*/>', '<Resource Include="@(_MicaSupportLanguageExtra->''Resources\Licenses\license.%(Identity).txt'')" Condition="Exists(''Resources\Licenses\license.en.txt'')" />'

        if ($patchedPropsContent -ne $propsContent) {
            [System.IO.File]::WriteAllText($languagesPropsPath, $patchedPropsContent, $utf8NoBom)
            Push-Location $patchWorkDir
            try {
                & $sevenZip u $patchedTemplateZip "Languages.props" | Out-Null
            }
            finally {
                Pop-Location
            }
            if ($LASTEXITCODE -ne 0) {
                ThrowAndPause "Failed to patch MicaSetup template Languages.props."
            }

            $templateJsonPath = $patchedTemplateZip -replace '\\', '/'
            $micaConfigContent = [System.IO.File]::ReadAllText((Join-Path (Get-Location) "micasetup.json"))
            $patchedConfigContent = [regex]::Replace($micaConfigContent, '"Template"\s*:\s*"[^"]*"', "`"Template`": `"$templateJsonPath`"", 1)
            [System.IO.File]::WriteAllText($patchedConfigPath, $patchedConfigContent, $utf8NoBom)
            $configToUse = $patchedConfigPath
        }
    }

    # makemica reads the config file in the Build directory
    & $exePath $configToUse
    $makemicaExitCode = $LASTEXITCODE
}
finally {
    Remove-Item $patchedConfigPath -Force -ErrorAction SilentlyContinue
    Remove-Item $patchWorkDir -Recurse -Force -ErrorAction SilentlyContinue
}

if ($makemicaExitCode -ne 0) {
    ThrowAndPause "Installer build failed."
}

if (-not (Test-Path ".\QuickLook.exe")) {
    ThrowAndPause "Installer was not created: QuickLook.exe"
}

Write-Host "Renaming installer"
Rename-Item ".\QuickLook.exe" "QuickLook-$version.exe"

Write-Host "Removing temporary 7z package"
Remove-Item ".\Package.7z" -Force -ErrorAction SilentlyContinue

Write-Host "Installer created: QuickLook-$version.exe"
