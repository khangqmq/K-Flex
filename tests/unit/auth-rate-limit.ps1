$ErrorActionPreference = 'Stop'
$scriptPath = Join-Path $PSScriptRoot '../../apps/backend/src/Api/AuthRateLimit.lua'
$digest = Get-Content -Raw -LiteralPath $scriptPath | docker compose exec -T redis redis-cli -x SCRIPT LOAD
if ($LASTEXITCODE -ne 0 -or $digest -notmatch '^[0-9a-f]{40}$') { throw 'Could not load the rate limiter' }

$prefix = "auth-test:$([guid]::NewGuid().ToString('N'))"
$commands = @(
    1..6 | ForEach-Object { "EVALSHA $digest 2 ${prefix}:account-ip ${prefix}:email" }
    1..31 | ForEach-Object { "EVALSHA $digest 2 ${prefix}:shared-ip ${prefix}:email-$_" }
)
$results = $commands | docker compose exec -T redis redis-cli --raw
if ($LASTEXITCODE -ne 0 -or $results.Count -ne $commands.Count -or
    $results[0..4] -ne '0' -or $results[6..35] -ne '0' -or
    [int]$results[5] -notin (1..61) -or [int]$results[36] -notin (1..61)) {
    throw 'The limiter must allow five requests per account and thirty per IP before returning a retry delay'
}
Write-Output 'Rate limiter account and IP boundaries passed.'
