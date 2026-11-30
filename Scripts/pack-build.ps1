$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$solution = Join-Path $root "QuickLook.slnx"

function Fail([string]$message) {
    Write-Host $message -ForegroundColor Red
    exit 1
}

$vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
if (-not (Test-Path $vswhere)) {
    Fail "vswhere.exe was not found."
}

$msbuild = & $vswhere -latest -requires Microsoft.Component.MSBuild -find "MSBuild\**\Bin\MSBuild.exe" | Select-Object -First 1
if (-not $msbuild) {
    Fail "MSBuild.exe was not found."
}

$vsInstall = & $vswhere -latest -property installationPath
$arm64Compiler = Get-ChildItem (Join-Path $vsInstall "VC\Tools\MSVC") -Recurse -Filter cl.exe -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -match '\\Hostx64\\arm64\\cl.exe$' } |
    Select-Object -First 1

[xml]$solutionXml = Get-Content -Path $solution
$projects = New-Object System.Collections.Generic.List[string]
foreach ($node in $solutionXml.SelectNodes("//Project")) {
    $path = $node.GetAttribute("Path")
    if ([string]::IsNullOrWhiteSpace($path)) {
        continue
    }

    # The installer is produced by pack-msi.ps1 after the application is built.
    if ($path -like "*QuickLook.Installer.wixproj") {
        continue
    }

    if (-not $arm64Compiler -and $path -like "*QuickLook.NativeArm64.vcxproj") {
        Write-Host "Skipping QuickLook.NativeArm64 because the ARM64 compiler is not installed."
        continue
    }

    $projects.Add(($path -replace "/", "\"))
}

if ($projects.Count -eq 0) {
    Fail "No projects were found in QuickLook.slnx."
}

$filter = Join-Path $root "QuickLook.pack.slnf"
$filterJson = @{
    solution = @{
        path     = "QuickLook.slnx"
        projects = $projects
    }
} | ConvertTo-Json -Depth 5
[System.IO.File]::WriteAllText($filter, $filterJson)

try {
    Write-Host "Restoring packages"
    & $msbuild $filter /t:Restore /p:Configuration=Release /m /nologo /v:m
    if ($LASTEXITCODE -ne 0) {
        Fail "NuGet restore failed."
    }

    Write-Host "Building Release"
    & $msbuild $filter /m /p:BuildInParallel=true /p:Configuration=Release /nologo /v:m
    if ($LASTEXITCODE -ne 0) {
        Fail "Release build failed."
    }
}
finally {
    Remove-Item $filter -Force -ErrorAction SilentlyContinue
}

$exe = Join-Path $root "Build\Release\QuickLook.exe"
if (-not (Test-Path $exe)) {
    Fail "Build\Release\QuickLook.exe was not created."
}

Write-Host "Release build created: $exe"
