$ErrorActionPreference = 'Stop'
$webRoot = Join-Path $PSScriptRoot 'InternetCafe/apps/admin-web'
$backendProject = Join-Path $PSScriptRoot 'InternetCafe/apps/backend/InternetCafe.Backend'
$publishRoot = Join-Path $PSScriptRoot 'dist/production'
$savedWebRoot = $env:CAFE_WEB_ROOT
Push-Location $webRoot
try {
    & npm.cmd ci --no-audit --no-fund
    if ($LASTEXITCODE -ne 0) { throw 'npm ci failed.' }
    & npm.cmd run build
    if ($LASTEXITCODE -ne 0) { throw 'Frontend build failed.' }
    $env:CAFE_WEB_ROOT = Join-Path $webRoot 'dist'
    & node --test (Join-Path $PSScriptRoot 'testing/production/artifacts.test.mjs')
    if ($LASTEXITCODE -ne 0) { throw 'Production artifact checks failed.' }
    & dotnet publish $backendProject -c Release -o $publishRoot --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Backend publish failed.' }
    $env:CAFE_WEB_ROOT = Join-Path $publishRoot 'wwwroot'
    & node --test (Join-Path $PSScriptRoot 'testing/production/artifacts.test.mjs')
    if ($LASTEXITCODE -ne 0) { throw 'Published artifact checks failed.' }
    Write-Host "Production output: $publishRoot"
    Write-Host "Configure ConnectionStrings__InternetCafe, then run: dotnet `"$publishRoot/InternetCafe.Backend.dll`" --environment Production --urls http://127.0.0.1:5055 --contentRoot `"$publishRoot`""
} finally {
    [Environment]::SetEnvironmentVariable('CAFE_WEB_ROOT', $savedWebRoot, 'Process')
    Pop-Location
}
