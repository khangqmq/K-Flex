using Netflix.Modules.Catalog;

namespace Netflix.Api;

internal static class CatalogEndpoints
{
    public static void MapCatalog(this WebApplication app)
    {
        var catalog = app.MapGroup("/api/catalog");
        catalog.MapGet("/home", async (
            CatalogReader reader, CatalogCache cache, HttpContext context, CancellationToken cancellationToken) =>
        {
            var home = await cache.GetAsync("home", reader.GetHomeAsync, cancellationToken);
            SetPublicCache(context);
            return Results.Ok(home);
        });
        catalog.MapGet("/filters", async (
            CatalogReader reader, CatalogCache cache, HttpContext context, CancellationToken cancellationToken) =>
        {
            var filters = await cache.GetAsync("filters", reader.GetFiltersAsync, cancellationToken);
            SetPublicCache(context);
            return Results.Ok(filters);
        });
        catalog.MapGet("/movies", async (
            string? genre, string? type, string? country, short? year, Guid? after, int? limit,
            CatalogReader reader, CatalogCache cache,
            HttpContext context, CancellationToken cancellationToken) =>
        {
            var pageSize = limit ?? 12;
            if (pageSize is < 1 or > 48 || year is < 1000 or > 9999 ||
                (type is not null && type is not ("movie" or "series")) ||
                (country is not null && (country.Length != 2 || !country.All(char.IsAsciiLetter))) ||
                (genre is not null && (genre.Length is < 1 or > 50 ||
                    !genre.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-'))))
            {
                return Results.Problem(statusCode: 400, title: "Invalid catalog filters.");
            }

            var filter = new MovieFilter(genre, type, country?.ToUpperInvariant(), year);
            var movies = after is null && limit is null
                ? await cache.GetAsync($"movies:{pageSize}:{genre}:{type}:{filter.Country}:{year}",
                    token => reader.GetMoviesAsync(filter, after, pageSize, token), cancellationToken)
                : await reader.GetMoviesAsync(filter, after, pageSize, cancellationToken);
            SetPublicCache(context);
            return Results.Ok(movies);
        });
        catalog.MapGet("/movies/{id:guid}", async (
            Guid id, CatalogReader reader, CatalogCache cache, HttpContext context, CancellationToken cancellationToken) =>
        {
            var movie = await cache.GetAsync($"movie:v3:{id:D}", token => reader.GetMovieAsync(id, token), cancellationToken);
            if (movie is null)
            {
                context.Response.Headers.CacheControl = "public, max-age=5, s-maxage=8";
                return Results.Problem(statusCode: 404, title: "Movie not found.");
            }
            SetPublicCache(context);
            return Results.Ok(movie);
        });
    }

    private static void SetPublicCache(HttpContext context) =>
        context.Response.Headers.CacheControl = "public, max-age=10, s-maxage=20";
}
