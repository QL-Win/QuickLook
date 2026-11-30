Set-Location $PSScriptRoot

powershell -ExecutionPolicy Bypass -File ".\pack-build.ps1"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

powershell -ExecutionPolicy Bypass -File ".\pack-nuget.ps1"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

powershell -ExecutionPolicy Bypass -File ".\pack-msi.ps1"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

powershell -ExecutionPolicy Bypass -File ".\pack-7z.ps1"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

powershell -ExecutionPolicy Bypass -File ".\pack-setup.ps1"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

powershell -ExecutionPolicy Bypass -File ".\pack-appx.ps1"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

powershell -ExecutionPolicy Bypass -File ".\sign-appx.ps1"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Pause
