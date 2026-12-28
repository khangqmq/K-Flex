param([string]$RepositoryRoot = (Join-Path $PSScriptRoot '../..'))

$ErrorActionPreference = 'Stop'
dotnet run --project (Join-Path $PSScriptRoot 'ModuleBoundaries.csproj') -- $RepositoryRoot
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
