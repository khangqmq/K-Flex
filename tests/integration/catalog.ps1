param([int]$Port = 8080)
$ErrorActionPreference = 'Stop'
$baseUrl = "http://127.0.0.1:$Port/api/catalog"

$facets = Invoke-RestMethod "$baseUrl/filters"
if ($facets.countries.code -notcontains 'NL' -or $facets.years -notcontains 2010) {
    throw 'Available countries or years did not come from the catalog'
}
$single = Invoke-RestMethod "$baseUrl/movies?type=movie&country=nl&year=2010&genre=fantasy"
if ($single.items.Count -ne 1 -or $single.items[0].title -ne 'Sintel') {
    throw 'Combined catalog filters returned incorrect films'
}
$series = Invoke-RestMethod "$baseUrl/movies?type=series&country=NL&year=2013"
if ($series.items.Count -ne 1 -or $series.items[0].title -ne 'Caminandes') {
    throw 'The series listing did not return Caminandes'
}
$movies = Invoke-RestMethod "$baseUrl/movies?type=movie"
if ($movies.items.title -contains 'Caminandes') { throw 'Movies included a series' }
if ($movies.items.Count -ne 12 -or -not $movies.nextCursor) { throw 'Expected 12 films and a next page' }
$moreMovies = Invoke-RestMethod "$baseUrl/movies?type=movie&after=$($movies.nextCursor)"
if ($moreMovies.items.Count -ne 12 -or -not $moreMovies.nextCursor -or
    @($moreMovies.items | Where-Object { $movies.items.id -contains $_.id }).Count) {
    throw 'The next 12-film page did not contain distinct titles'
}
$lastMovies = Invoke-RestMethod "$baseUrl/movies?type=movie&after=$($moreMovies.nextCursor)"
$listedIds = @($movies.items.id) + @($moreMovies.items.id)
if ($lastMovies.items.Count -lt 2 -or @($lastMovies.items | Where-Object { $listedIds -contains $_.id }).Count) {
    throw 'The third page did not contain the remaining films'
}
$archiveFilms = Invoke-RestMethod "$baseUrl/movies?type=movie&country=US"
$trainFilm = $archiveFilms.items | Where-Object title -EQ 'The Great Train Robbery' | Select-Object -First 1
if ($archiveFilms.items.Count -lt 10 -or -not $trainFilm) { throw 'The Library of Congress collection is missing films' }
$trainDetail = Invoke-RestMethod "$baseUrl/movies/$($trainFilm.id)"
if ($trainDetail.sourceUrl -ne 'https://www.loc.gov/item/00694220/' -or
    $trainDetail.attribution -notmatch 'Library of Congress' -or $trainDetail.trailerUrl) {
    throw 'The archive credit or source link is incorrect'
}
$newRelease = Invoke-RestMethod "$baseUrl/movies?type=movie&year=2026"
if ($newRelease.items.title -notcontains 'Singularity') { throw 'The expanded catalog release is missing' }
$spain = Invoke-RestMethod "$baseUrl/movies?type=movie&country=ES&year=2018"
if ($spain.items.title -notcontains 'Hero') { throw 'The expanded catalog country filter is missing Hero' }
$differentCountry = Invoke-RestMethod "$baseUrl/movies?country=US"
if ($differentCountry.items.title -contains 'Sintel') { throw 'The country filter was ignored' }
$response = Invoke-WebRequest "$baseUrl/home" -UseBasicParsing
if ($response.Headers['Cache-Control'] -notmatch 'public') { throw 'Catalog response must allow public caching' }
$homeCatalog = $response.Content | ConvertFrom-Json
if ($homeCatalog.rows.Count -lt 2 -or $homeCatalog.genres.Count -lt 2) { throw 'Seeded collections or genres are missing' }
if ($homeCatalog.rows[0].movies[0].title -ne 'Sintel') { throw 'Featured row does not follow its stored rank' }

$page = Invoke-RestMethod "$baseUrl/movies?type=movie&country=NL&genre=fantasy&limit=1"
if ($page.items.Count -ne 1 -or -not $page.nextCursor) { throw 'Expected a keyset continuation' }
$next = Invoke-RestMethod "$baseUrl/movies?type=movie&country=NL&genre=fantasy&limit=1&after=$($page.nextCursor)"
if ($next.items.Count -ne 1 -or $next.items[0].id -eq $page.items[0].id) { throw 'The cursor repeated or skipped the next movie' }
$movieId = $homeCatalog.rows[0].movies[0].id
$movie = Invoke-RestMethod "$baseUrl/movies/$movieId"
if ($movie.movie.title -ne 'Sintel' -or $movie.genres.slug -notcontains 'fantasy' -or
    $movie.contentType -ne 'movie' -or $movie.countries.name -notcontains 'Netherlands' -or -not $movie.attribution) {
    throw 'Movie details do not match the seeded data'
}
$poster = Invoke-WebRequest "http://127.0.0.1:$Port$($movie.movie.posterPath)" -UseBasicParsing
if ($poster.Headers['Content-Type'] -notmatch '^image/') { throw 'Movie artwork was not served' }
try {
    Invoke-WebRequest "$baseUrl/movies/$([guid]::Empty)" -UseBasicParsing | Out-Null
    throw 'Missing movies must return 404'
} catch {
    if ($_.Exception.Response.StatusCode -ne 404) { throw }
}
Write-Output 'Catalog collections, combined filters, series, pagination, movie details, artwork and cache headers passed.'
