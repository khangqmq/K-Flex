param([int]$Port = 8080)
$ErrorActionPreference = 'Stop'
$url = "http://127.0.0.1:$Port/api/search"
function Invoke-CatalogSql([string]$Sql) {
    $Sql | docker compose exec -T postgres psql -X -U netflix -d netflix -v ON_ERROR_STOP=1
    if ($LASTEXITCODE -ne 0) { throw 'Search fixture SQL failed' }
}

$movieId = [guid]::NewGuid().ToString()
$otherId = [guid]::NewGuid().ToString()
$word = 'searchcheck' + [guid]::NewGuid().ToString('N')
$suggestions = Invoke-RestMethod "${url}/suggestions?q=S"
if ($suggestions.Count -gt 8 -or $suggestions.title -notcontains 'Spring' -or
    $suggestions.title -notcontains 'Tears of Steel' -or @($suggestions | Where-Object title -NotMatch 's').Count) {
    throw 'Single-letter suggestions did not return titles containing the letter'
}
$literal = Invoke-RestMethod "${url}/suggestions?q=%25"
if ($literal.Count) { throw 'A literal percent sign should not match every movie' }

try {
    Invoke-CatalogSql "INSERT INTO catalog.movies (id, title, overview, attribution) VALUES ('$movieId', 'Interstellar', '$word', 'Test fixture'), ('$otherId', 'Search fixture', '$word', 'Test fixture');"
    $typo = Invoke-RestMethod "${url}?q=intersteller"
    if ($typo.items[0].id -ne $movieId) { throw 'Misspelled title did not find Interstellar' }
    $descriptionTypo = Invoke-RestMethod "${url}?q=mountan"
    if ($descriptionTypo.items.title -notcontains 'Spring') { throw 'Misspelled description did not find Spring' }

    $first = Invoke-RestMethod "${url}?q=$word&limit=1"
    if ($first.items.Count -ne 1 -or -not $first.nextCursor) { throw 'Description search did not return a continuation' }
    $second = Invoke-RestMethod "${url}?q=$word&limit=1&after=$($first.nextCursor)"
    if ($second.items.Count -ne 1 -or $second.items[0].id -eq $first.items[0].id -or $second.nextCursor) {
        throw 'Search cursor produced a duplicate or incorrect final page'
    }
    try {
        Invoke-WebRequest "${url}?q=intersteller&after=$($first.nextCursor)" -UseBasicParsing | Out-Null
        throw 'A cursor from a different search was accepted'
    } catch {
        if ($_.Exception.Response.StatusCode -ne 400) { throw }
    }

    Invoke-CatalogSql "UPDATE catalog.movies SET title = 'Quasar Rendezvous', release_year = 2001 WHERE id = '$movieId';"
    $renamed = Invoke-RestMethod "${url}?q=Quasar%20Rendezvous"
    if ($renamed.items[0].id -ne $movieId -or $renamed.items[0].releaseYear -ne 2001) {
        throw 'Search was stale after the title update'
    }
    $oldName = Invoke-RestMethod "${url}?q=intersteller"
    if ($oldName.items.id -contains $movieId) { throw 'The old title was still searchable' }

    Invoke-CatalogSql "UPDATE catalog.movies SET deleted_at = now() WHERE id = '$movieId';"
    $deleted = Invoke-RestMethod "${url}?q=Quasar%20Rendezvous"
    if ($deleted.items.id -contains $movieId) { throw 'A deleted movie was still searchable' }
} finally {
    Invoke-CatalogSql "DELETE FROM catalog.movies WHERE id IN ('$movieId', '$otherId');"
}
Write-Output 'Search title typos, descriptions, pagination, immediate updates and deletion passed.'
