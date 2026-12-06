param([int]$Port = 8080)
$ErrorActionPreference = 'Stop'

function Invoke-Compose {
    docker compose @args
    if ($LASTEXITCODE -ne 0) { throw "docker compose $args failed" }
}

$baseUrl = "http://127.0.0.1:$Port"
$page = Invoke-WebRequest "$baseUrl/" -UseBasicParsing
if ($page.Content -notmatch '<app-root') { throw 'Angular entry point missing' }
foreach ($endpoint in @('/health/live', '/health/ready')) {
    Invoke-WebRequest "$baseUrl$endpoint" -UseBasicParsing | Out-Null
}
$system = Invoke-RestMethod "$baseUrl/api/system"
if ($system.status -ne 'online') { throw 'API route did not respond through the proxy' }
try {
    Invoke-WebRequest "$baseUrl/metrics" -UseBasicParsing | Out-Null
    throw 'Metrics were accessible through the public proxy'
} catch {
    if ($_.Exception.Response.StatusCode -ne 404) { throw }
}

foreach ($sqlTest in Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.sql') {
    Get-Content -Raw -LiteralPath $sqlTest.FullName |
        docker compose exec -T postgres psql -X -U netflix -d netflix -v ON_ERROR_STOP=1
    if ($LASTEXITCODE -ne 0) { throw "Database assertions failed in $($sqlTest.Name)" }
}

$jobId = [guid]::NewGuid().ToString()
Invoke-Compose exec -T postgres psql -X -U netflix -d netflix -v ON_ERROR_STOP=1 -c `
    "INSERT INTO platform.jobs (id, kind, payload, dedup_key, max_attempts) VALUES ('$jobId', 'system.noop', '{}', '$jobId', 1);"
for ($attempt = 0; $attempt -lt 20; $attempt++) {
    $state = Invoke-Compose exec -T postgres psql -X -U netflix -d netflix -Atc "SELECT state FROM platform.jobs WHERE id = '$jobId';"
    if ($state -eq 'succeeded') { break }
    Start-Sleep -Seconds 1
}
if ($state -ne 'succeeded') { throw 'Worker did not complete the sample job' }

Invoke-Compose stop api2
try {
    Invoke-WebRequest "$baseUrl/health/live" -UseBasicParsing | Out-Null
} finally {
    Invoke-Compose start api2
}
Write-Output 'Angular, API readiness and routing, private metrics, schema checks, worker and API failover passed.'
