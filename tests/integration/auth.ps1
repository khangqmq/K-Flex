param([int]$Port = 8080, [switch]$SkipAdmin)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Net.Http
$handler = [System.Net.Http.HttpClientHandler]::new()
$handler.UseCookies = $false
$client = [System.Net.Http.HttpClient]::new($handler)
$client.BaseAddress = [uri]"http://127.0.0.1:$Port"
$email = "auth-$([guid]::NewGuid().ToString('N'))@example.com"
$password = [guid]::NewGuid().ToString('N')
$admin = "admin-$([guid]::NewGuid().ToString('N'))@example.com"

function Request($Method, $Path, $Expected, $Body, $Cookie, $Token, $ForwardedFor) {
    $request = [System.Net.Http.HttpRequestMessage]::new($Method, "/api/auth/$Path")
    try {
        if ($null -ne $Body) {
            $request.Content = [System.Net.Http.StringContent]::new(
                ($Body | ConvertTo-Json -Compress), [Text.Encoding]::UTF8, 'application/json')
        }
        if ($Cookie) { $request.Headers.Add('Cookie', $Cookie) }
        if ($Token) { $request.Headers.Authorization = [System.Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $Token) }
        if ($ForwardedFor) { $request.Headers.Add('X-Forwarded-For', $ForwardedFor) }
        $response = $client.SendAsync($request).GetAwaiter().GetResult()
        try {
            $content = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            if ([int]$response.StatusCode -ne $Expected) {
                throw "$Method $Path expected $Expected, got $([int]$response.StatusCode)."
            }
            if (-not $response.Headers.CacheControl.NoStore) { throw "$Method $Path missing Cache-Control: no-store" }
            return @{
                Content = $content
                Cookie = if ($response.Headers.Contains('Set-Cookie')) { @($response.Headers.GetValues('Set-Cookie'))[0] }
            }
        } finally { $response.Dispose() }
    } finally { $request.Dispose() }
}

try {
    $registration = @{ email = $email; password = $password; profileName = 'Demo'; role = 'admin' }
    $created = Request POST register 202 $registration
    $registration.password = [guid]::NewGuid().ToString('N')
    $duplicate = Request POST register 202 $registration
    if ($created.Content -cne $duplicate.Content -or $created.Cookie -or $duplicate.Cookie) { throw 'Registration disclosed account existence' }

    $badLogin = Request POST login 401 @{ email = $email; password = $registration.password }
    $unknown = Request POST login 401 @{ email = "unknown-$email"; password = $registration.password }
    $badProblem = $badLogin.Content | ConvertFrom-Json
    $unknownProblem = $unknown.Content | ConvertFrom-Json
    if ($badProblem.title -cne $unknownProblem.title -or $badProblem.type -cne $unknownProblem.type -or
        $badProblem.status -ne $unknownProblem.status) { throw 'Login disclosed account existence' }

    $login = Request POST login 200 @{ email = $email.ToUpperInvariant(); password = $password; rememberMe = $true; role = 'admin' }
    if ($login.Cookie -notmatch 'httponly' -or $login.Cookie -notmatch 'secure' -or
        $login.Cookie -notmatch 'samesite=strict' -or $login.Cookie -notmatch 'max-age=2592000') { throw 'Invalid remember-me cookie' }
    $cookie = $login.Cookie.Split(';')[0]
    $session = $login.Content | ConvertFrom-Json
    $me = (Request GET me 200 -Token $session.accessToken).Content | ConvertFrom-Json
    if ($session.expiresIn -ne 600 -or $me.role -ne 'viewer' -or $session.accountId -ne $me.id -or $session.role -ne $me.role) {
        throw 'Invalid access lifetime, account id or role escalation'
    }
    Request PATCH me 405 @{ role = 'admin' } -Token $session.accessToken | Out-Null
    Request GET me 401 -Cookie $cookie | Out-Null
    Request POST refresh 415 -Cookie $cookie | Out-Null
    $rotation = Request POST refresh 200 @{} $cookie
    $refreshed = $rotation.Content | ConvertFrom-Json
    if ($refreshed.accessToken -eq $session.accessToken -or $refreshed.accountId -ne $session.accountId -or
        $refreshed.role -ne $session.role) {
        throw 'Refresh reused the token or changed its account'
    }
    $currentCookie = $rotation.Cookie.Split(';')[0]
    Request POST logout 204 @{} $currentCookie | Out-Null
    Request POST refresh 401 @{} $currentCookie | Out-Null
    Request POST refresh 401 @{} $cookie | Out-Null
    Request GET me 401 -Token $refreshed.accessToken | Out-Null
    Request GET me 401 -Token $session.accessToken | Out-Null

    $failures = @{ email = "limited-$email"; password = $password }
    1..5 | ForEach-Object { Request POST login 401 $failures | Out-Null }
    $failures.email = $failures.email.ToUpperInvariant()
    Request POST login 429 $failures | Out-Null

    if (-not $SkipAdmin) {
        $password | docker compose exec -T api dotnet Netflix.Api.dll create-admin $admin
        if ($LASTEXITCODE -ne 0) { throw 'CLI admin creation failed' }
        $adminLogin = Request POST login 200 @{ email = $admin; password = $password }
        if ($adminLogin.Cookie -match 'max-age=|expires=') { throw 'Non-persistent login created a persistent cookie' }
        $adminToken = ($adminLogin.Content | ConvertFrom-Json).accessToken
        $adminMe = (Request GET me 200 -Token $adminToken).Content | ConvertFrom-Json
        if ($adminMe.role -ne 'admin') { throw 'CLI-created admin could not log in as admin' }

        $profileCount = docker compose exec -T postgres psql -X -U netflix -d netflix -Atc "SELECT count(*) FROM identity.profiles p JOIN identity.accounts a ON p.account_id = a.id WHERE a.email = '$email' AND p.name = 'Demo';"
        if ($LASTEXITCODE -ne 0 -or $profileCount -ne '1') { throw 'Registration did not create exactly one first profile' }
    }

    # The addresses in an incoming forwarded header must not bypass the proxy's IP limit.
    $ipBlocked = $false
    for ($attempt = 1; $attempt -le 31; $attempt++) {
        $body = @{ email = "$attempt-$email"; password = $password }
        try { Request POST login 401 $body -ForwardedFor "203.0.113.$attempt" | Out-Null }
        catch {
            if ($_.Exception.Message -notmatch 'got 429') { throw }
            $ipBlocked = $true
            break
        }
    }
    if (-not $ipBlocked) { throw 'IP rate limit did not block requests with different emails' }
    Write-Output 'Authentication integration checks passed.'
} finally {
    $client.Dispose()
}
