$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$dbName = 'InternetCafeTests_' + [Guid]::NewGuid().ToString('N')
$testRoot = Join-Path $repoRoot "dist/$dbName"
$project = Join-Path $repoRoot 'InternetCafe/apps/backend/InternetCafe.Backend'
New-Item -ItemType Directory -Path $testRoot | Out-Null
$schema = (Get-Content -LiteralPath (Join-Path $repoRoot 'Database/InternetCafe Final.sql') -Raw -Encoding UTF8).Replace('InternetCafeDB', $dbName)
if ($schema.Contains('InternetCafeDB') -or $dbName -notmatch '^InternetCafeTests_[a-f0-9]{32}$') { throw 'Invalid test database name.' }
$sqlPath = Join-Path $testRoot 'schema.sql'
Set-Content -LiteralPath $sqlPath -Value $schema -Encoding UTF8
$envNames = @('ConnectionStrings__InternetCafe', 'ASPNETCORE_ENVIRONMENT', 'CAFE_TEST_BASE_URL', 'CAFE_TEST_ALLOW_WRITES')
$saved = @{}
foreach ($name in $envNames) { $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
$backend = $null
try {
    & dotnet build $project --nologo --verbosity quiet
    if ($LASTEXITCODE -ne 0) { throw 'Backend build failed.' }
    & sqllocaldb start MSSQLLocalDB
    if ($LASTEXITCODE -ne 0) { throw 'LocalDB start failed.' }
    & sqlcmd -S '(localdb)\MSSQLLocalDB' -E -b -i $sqlPath -o (Join-Path $testRoot 'schema.log')
    if ($LASTEXITCODE -ne 0) { throw 'Isolated schema initialization failed; see schema.log.' }
    # A dynamic loopback port avoids stopping or reusing an existing application.
    $env:ConnectionStrings__InternetCafe = "Server=(localdb)\MSSQLLocalDB;Database=$dbName;Integrated Security=true;TrustServerCertificate=true;MultipleActiveResultSets=true"
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    $env:CAFE_TEST_ALLOW_WRITES = '1'
    $log = Join-Path $testRoot 'backend.log'
    $backend = Start-Process dotnet -ArgumentList @("`"$project/bin/Debug/net10.0/InternetCafe.Backend.dll`"", '--urls', 'http://127.0.0.1:0', '--contentRoot', "`"$project`"") -PassThru -WindowStyle Hidden -RedirectStandardOutput $log -RedirectStandardError (Join-Path $testRoot 'backend.err.log')
    $ready = $false
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        if ($backend.HasExited) { throw "Backend exited; inspect $testRoot" }
        $logText = Get-Content -LiteralPath $log -Raw -ErrorAction SilentlyContinue
        if ($logText -match 'Now listening on: (http://127\.0\.0\.1:\d+)') { $env:CAFE_TEST_BASE_URL = $Matches[1]; $ready = $true; break }
        Start-Sleep -Milliseconds 500
    }
    if (!$ready) { throw "Backend did not become ready; inspect $testRoot" }
    & python (Join-Path $PSScriptRoot 'test_security.py')
    if ($LASTEXITCODE -ne 0) { throw 'Real-backend security tests failed.' }
    Stop-Process -Id $backend.Id
    $backend.WaitForExit()
    $publishRoot = Join-Path $testRoot 'publish'
    & dotnet publish $project -c Release -o $publishRoot --nologo --verbosity quiet
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed. Build admin-web first with npm run build.' }
    # Removing a fixture only in our unique test DB proves Production cannot seed it again.
    & sqlcmd -S '(localdb)\MSSQLLocalDB' -E -b -d $dbName -Q "DELETE FROM dbo.App_Tokens WHERE Account_ID IN (SELECT Account_ID FROM dbo.App_Accounts WHERE Username = 'owner'); DELETE FROM dbo.App_Accounts WHERE Username = 'owner';"
    if ($LASTEXITCODE -ne 0) { throw 'Production fixture setup failed.' }
    $env:ASPNETCORE_ENVIRONMENT = 'Production'
    $log = Join-Path $testRoot 'production.log'
    $backend = Start-Process dotnet -ArgumentList @("`"$publishRoot/InternetCafe.Backend.dll`"", '--urls', 'http://127.0.0.1:0', '--contentRoot', "`"$publishRoot`"") -PassThru -WindowStyle Hidden -RedirectStandardOutput $log -RedirectStandardError (Join-Path $testRoot 'production.err.log')
    $ready = $false
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        if ($backend.HasExited) { throw "Production backend exited; inspect $testRoot" }
        $logText = Get-Content -LiteralPath $log -Raw -ErrorAction SilentlyContinue
        if ($logText -match 'Now listening on: (http://127\.0\.0\.1:\d+)') { $env:CAFE_TEST_BASE_URL = $Matches[1]; $ready = $true; break }
        Start-Sleep -Milliseconds 500
    }
    if (!$ready) { throw 'Production backend did not become ready.' }
    & python (Join-Path $repoRoot 'testing/production/test_http.py')
    if ($LASTEXITCODE -ne 0) { throw 'Published production HTTP tests failed.' }
} finally {
    if ($backend -and !$backend.HasExited) { Stop-Process -Id $backend.Id; $backend.WaitForExit() }
    foreach ($name in $envNames) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
    # The only database dropped is the unique database created by this run.
    if ($dbName -match '^InternetCafeTests_[a-f0-9]{32}$') {
        & sqlcmd -S '(localdb)\MSSQLLocalDB' -E -b -Q "IF DB_ID('$dbName') IS NOT NULL BEGIN ALTER DATABASE [$dbName] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$dbName]; END"
        if ($LASTEXITCODE -ne 0) { Write-Warning "Could not clean up test database $dbName" }
    }
}
