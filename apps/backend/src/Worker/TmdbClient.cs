using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Netflix.Modules.Catalog;

namespace Netflix.Worker;

internal sealed class TmdbClient(HttpClient http)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };
    private static readonly Regex Tags = new("<[^<>]*>", RegexOptions.NonBacktracking);
    private static readonly Regex AssetPath = new(@"^/[A-Za-z0-9]+\.(jpg|png|webp)$", RegexOptions.NonBacktracking);

    public async Task<IReadOnlyList<TmdbMovie>> PopularAsync(bool probe, CancellationToken cancellation)
    {
        var attempts = probe ? 1 : 3;
        var list = await GetAsync<Results<MovieId>>("movie/popular?language=en-US&page=1", attempts, cancellation);
        if (list.Items is not { Length: > 0 } || list.Items.Any(movie => movie is null || movie.Id <= 0))
            throw new InvalidDataException("TMDB returned an incomplete popular list.");

        var movies = new List<TmdbMovie>();
        foreach (var id in list.Items.Select(movie => movie.Id).Distinct().Take(20))
        {
            var detail = await GetAsync<MovieDetail>($"movie/{id}?language=en-US&append_to_response=videos",
                attempts, cancellation);
            var title = PlainText(detail.Title);
            if (detail.Id != id || title.Length is 0 or > 200 ||
                detail.Genres is null || detail.Genres.Any(genre => genre is null) ||
                detail.ProductionCountries is null || detail.ProductionCountries.Any(country => country is null))
                throw new InvalidDataException("TMDB returned incomplete movie details.");
            if (detail.Adult)
                continue;

            var genres = detail.Genres.Select(genre =>
            {
                var name = PlainText(genre.Name);
                var slug = name == "Science Fiction" ? "sci-fi" :
                    string.Join('-', name.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));
                return new Genre(slug, name);
            }).Where(genre => genre.Slug.Length is > 0 and <= 50 &&
                genre.Slug.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-'))
                .DistinctBy(genre => genre.Slug).ToArray();
            var countries = detail.ProductionCountries.Where(country =>
                    country.Iso31661 is { Length: 2 } && country.Iso31661.All(char.IsAsciiLetterUpper))
                .Select(country => new Country(country.Iso31661!, PlainText(country.Name)))
                .Where(country => country.Name.Length > 0).DistinctBy(country => country.Code).ToArray();
            var trailer = detail.Videos?.Items?.FirstOrDefault(video =>
                video is { Site: "YouTube", Type: "Trailer", Key.Length: 11 } &&
                video.Key.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'));
            var year = DateOnly.TryParseExact(detail.ReleaseDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var released) ? (short?)released.Year : null;

            var rating = detail.VoteAverage is >= 0 and <= 10 ? detail.VoteAverage : null;
            movies.Add(new(id, title, PlainText(detail.Overview), year, rating,
                ImageUrl(detail.PosterPath, "w500"), ImageUrl(detail.BackdropPath, "w1280"),
                trailer is null ? null : $"https://www.youtube.com/watch?v={trailer.Key}", genres, countries));
        }
        if (movies.Count == 0)
            throw new InvalidDataException("TMDB returned no eligible movies.");
        return movies;
    }

    private async Task<T> GetAsync<T>(string path, int attempts, CancellationToken cancellation)
    {
        for (var attempt = 1; ; attempt++)
        {
            // One worker owns the job, and each attempt is spaced by at least 250 ms.
            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellation);
            var delay = TimeSpan.FromSeconds(1 << (attempt - 1));
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                using var result = await http.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (result.IsSuccessStatusCode)
                {
                    await result.Content.LoadIntoBufferAsync(1_000_000, timeout.Token);
                    return await result.Content.ReadFromJsonAsync<T>(JsonOptions, timeout.Token)
                        ?? throw new InvalidDataException("TMDB returned an empty response.");
                }

                if (result.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    var retryAfter = result.Headers.RetryAfter;
                    var requested = retryAfter?.Delta ?? (retryAfter?.Date - DateTimeOffset.UtcNow) ?? TimeSpan.FromSeconds(30);
                    if (attempt == attempts || requested > TimeSpan.FromSeconds(10))
                        throw new TmdbRateLimitException(requested);
                    if (requested > delay)
                        delay = requested;
                }
                else if (attempt == attempts || (int)result.StatusCode < 500 && result.StatusCode != HttpStatusCode.RequestTimeout)
                {
                    result.EnsureSuccessStatusCode();
                }
            }
            catch (HttpRequestException error) when (attempt < attempts && error.StatusCode is null)
            {
                // Retry a transport failure.
            }
            catch (OperationCanceledException) when (attempt < attempts && !cancellation.IsCancellationRequested)
            {
                // Retry a timed-out attempt.
            }
            await Task.Delay(delay + TimeSpan.FromMilliseconds(Random.Shared.Next(1, 251)), cancellation);
        }
    }

    private static string PlainText(string? value) => Tags.Replace(WebUtility.HtmlDecode(value ?? ""), "")
        .Replace("\0", "").Trim();

    private static string? ImageUrl(string? path, string size) =>
        path is { Length: <= 100 } && AssetPath.IsMatch(path) ? $"https://image.tmdb.org/t/p/{size}{path}" : null;

    private sealed record Results<T>([property: System.Text.Json.Serialization.JsonPropertyName("results")] T[]? Items);
    private sealed record MovieId(long Id);
    private sealed record Named(string? Name);
    private sealed record ProductionCountry(
        [property: System.Text.Json.Serialization.JsonPropertyName("iso_3166_1")] string? Iso31661, string? Name);
    private sealed record Video(string? Site, string? Type, string? Key);
    private sealed record MovieDetail(long Id, string? Title, string? Overview, string? ReleaseDate,
        string? PosterPath, string? BackdropPath, decimal? VoteAverage, bool Adult, Named[]? Genres,
        ProductionCountry[]? ProductionCountries, Results<Video>? Videos);
}

internal sealed class TmdbRateLimitException(TimeSpan retryAfter) : Exception("TMDB returned HTTP 429.")
{
    public TimeSpan RetryAfter { get; } = retryAfter;
}
