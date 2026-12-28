$ErrorActionPreference = 'Stop'
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$fixture = [IO.Path]::GetFullPath((Join-Path $tempRoot ([Guid]::NewGuid().ToString())))
$gate = Join-Path $PSScriptRoot 'module-boundaries.ps1'
$hostExecutable = (Get-Process -Id $PID).Path

function Write-Fixture($path, $content) {
    $path = Join-Path $fixture $path
    [void][IO.Directory]::CreateDirectory((Split-Path $path))
    [IO.File]::WriteAllText($path, $content)
}

function Assert-Gate($expectedExitCode, $expectedDiagnostics = @()) {
    $ErrorActionPreference = 'Continue'
    $output = (& $hostExecutable -NoProfile -File $gate -RepositoryRoot $fixture 2>&1 | Out-String)
    if ($LASTEXITCODE -ne $expectedExitCode) {
        throw "Expected exit $expectedExitCode but got ${LASTEXITCODE}: $output"
    }
    foreach ($diagnostic in $expectedDiagnostics) {
        if (!$output.Contains($diagnostic)) {
            throw "Expected '$diagnostic' in: $output"
        }
    }
}

try {
    foreach ($module in 'Activity', 'Billing', 'Catalog', 'Identity', 'Media', 'Playback', 'Search') {
        Write-Fixture "apps/backend/src/Modules/$module/$module.csproj" '<Project />'
    }
    Write-Fixture 'apps/backend/src/Platform/Platform.csproj' '<Project />'
    Write-Fixture 'apps/backend/src/Modules/Billing/Billing.csproj' @'
<Project><ItemGroup><ProjectReference Include="../../Platform/Platform.csproj" /></ItemGroup></Project>
'@
    Write-Fixture 'apps/backend/migrations/016_api.sql' @'
CREATE TABLE IF NOT EXISTS identity.accounts (id uuid);
CREATE FUNCTION identity.api_read() RETURNS uuid LANGUAGE sql AS $body$
    SELECT id FROM identity.accounts LIMIT 1;
$body$;
CREATE FUNCTION catalog.api_call_identity() RETURNS uuid LANGUAGE sql AS $$
    SELECT identity.api_read();
$$;
CREATE VIEW billing.allowed_view AS SELECT identity.api_read();
'@
    Write-Fixture 'apps/backend/src/Modules/Billing/Allowed.cs' @'
class Allowed
{
    const string Query = """
        -- SELECT * FROM media.assets
        SELECT identity.api_read(), 'identity.verify_email' FROM billing.subscriptions
        """;
}
'@
    Assert-Gate 0

    Write-Fixture 'apps/backend/src/Modules/Billing/Billing.csproj' @'
<Project><ItemGroup><ProjectReference Include="../Identity/Identity.csproj" /></ItemGroup></Project>
'@
    Write-Fixture 'apps/backend/src/Modules/Billing/Forbidden.cs' @'
class Forbidden
{
    const string QuotedTable = @"SELECT * FROM ""identity"" /* table /* nested */ comment */ .
        ""accounts""";
    const string PrivateFunction = "SELECT identity.internal_read()";
    const string SplitTable = "SELECT * FROM ide" + "ntity.accounts";
    const string Sequence = "SELECT nextval('playback.session_epoch')";
    const string Undeclared = "SELECT identity.api_undeclared()";
    const string NamedLikeFunction = "INSERT INTO identity.api_read (id) VALUES ($1)";
    const string SearchPath = "SET LOCAL search_path TO identity";
    const string BareRelation = "identity.accounts";
}
'@
    Write-Fixture 'apps/backend/src/Modules/Identity/Forbidden.cs' @'
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Netflix.Api")]
'@
    Write-Fixture 'apps/backend/src/Api/Forbidden.sql' @'
SELECT * FROM catalog.movies;
SELECT set_config('search_path', 'catalog', true);
'@
    Write-Fixture 'apps/backend/src/Worker/Forbidden.cs' @'
class Forbidden
{
    const string Schema = "identity";
    const string Interpolated = $"SELECT * FROM {Schema}.accounts";
}
'@
    Write-Fixture 'apps/backend/migrations/017_forbidden.sql' @'
CREATE FUNCTION catalog.api_leak() RETURNS uuid LANGUAGE sql AS $$
    SELECT id FROM identity.accounts LIMIT 1;
$$;
CREATE OR REPLACE VIEW media.leaky_view AS SELECT * FROM identity.accounts;
CREATE MATERIALIZED VIEW media.leaky_materialized_view AS SELECT * FROM identity.accounts;
CREATE TABLE identity.api_fake (id uuid);
CREATE VIEW leaky_default_schema_view AS SELECT * FROM identity.accounts;
'@
    Write-Fixture 'apps/backend/src/Api/ForbiddenFakeApi.cs' 'class Forbidden { const string Sql = "SELECT * FROM identity.api_fake"; }'
    Assert-Gate 1 @(
        'apps/backend/src/Modules/Billing/Billing.csproj:1',
        'apps/backend/src/Modules/Billing/Forbidden.cs:3',
        'apps/backend/src/Modules/Billing/Forbidden.cs:5',
        'apps/backend/src/Modules/Billing/Forbidden.cs:6',
        'apps/backend/src/Modules/Billing/Forbidden.cs:7',
        'apps/backend/src/Modules/Billing/Forbidden.cs:8',
        'apps/backend/src/Modules/Billing/Forbidden.cs:9',
        'apps/backend/src/Modules/Billing/Forbidden.cs:10',
        'apps/backend/src/Modules/Billing/Forbidden.cs:11',
        'apps/backend/src/Modules/Identity/Forbidden.cs:1',
        'apps/backend/src/Api/Forbidden.sql:1',
        'apps/backend/src/Api/Forbidden.sql:2',
        'apps/backend/src/Api/ForbiddenFakeApi.cs:1',
        'apps/backend/src/Worker/Forbidden.cs:4',
        'apps/backend/migrations/017_forbidden.sql:2',
        'apps/backend/migrations/017_forbidden.sql:4',
        'apps/backend/migrations/017_forbidden.sql:5',
        'apps/backend/migrations/017_forbidden.sql:7'
    )

    Write-Output 'Boundary fixtures passed for permitted API calls and forbidden SQL and project references.'
}
finally {
    if ([IO.Path]::GetDirectoryName($fixture) -eq $tempRoot.TrimEnd('\', '/') -and (Test-Path -LiteralPath $fixture)) {
        [IO.Directory]::Delete($fixture, $true)
    }
}
