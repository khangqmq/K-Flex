param([int]$StoragePort = $(if ($env:STORAGE_PORT) { [int]$env:STORAGE_PORT } else { 9000 }))
$ErrorActionPreference = 'Stop'

function Invoke-Compose {
    docker compose @args
    if ($LASTEXITCODE -ne 0) { throw "docker compose $args failed" }
}

$curl = (Get-Command curl -CommandType Application | Select-Object -First 1).Source
$tempMedia = 'netflix-fixture-' + [guid]::NewGuid().ToString() + '.mp4'
$workerFile = "/tmp/$tempMedia"
$localFile = Join-Path ([IO.Path]::GetTempPath()) $tempMedia
$bucket = "http://127.0.0.1:$StoragePort/local-media"
$signing = @('--aws-sigv4', 'aws:amz:us-east-1:s3', '--user', 'netflix-local:netflix-local-storage')

try {
    & $curl -fsS --retry 5 --retry-connrefused --retry-delay 1 "http://127.0.0.1:$StoragePort/health" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Local S3 storage is not ready' }
    $status = & $curl -sS -o - -w '%{http_code}' @signing -X PUT $bucket
    if ($LASTEXITCODE -ne 0 -or (($status -join '') -notmatch '(200|409)$')) {
        throw 'Could not create the local S3 bucket'
    }

    Invoke-Compose exec -T worker ffmpeg -loglevel error -f lavfi -i 'testsrc2=size=320x180:rate=24' -t 2 '-c:v' libx264 $workerFile
    Invoke-Compose cp "worker:$workerFile" $localFile
    & $curl -fsS @signing -T $localFile "$bucket/fixtures/sample.mp4"
    if ($LASTEXITCODE -ne 0) { throw 'Could not upload the local video fixture' }

    foreach ($file in 'catalog.sql', 'seed.sql') {
        Get-Content -Raw -Encoding UTF8 "$PSScriptRoot/$file" |
            docker compose exec -T postgres psql -X -U netflix -d netflix -v ON_ERROR_STOP=1
        if ($LASTEXITCODE -ne 0) { throw "Could not apply $file" }
    }
    Invoke-Compose exec -T worker dotnet Netflix.Worker.dll send-demo-mail
    Write-Output 'Seeded the movie catalog, sample job, private MP4 fixture, and Mailpit email.'
} finally {
    docker compose exec -T worker rm -f $workerFile
    if (Test-Path -LiteralPath $localFile) { Remove-Item -LiteralPath $localFile }
}
