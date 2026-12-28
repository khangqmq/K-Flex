using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Netflix.Modules.Search;

namespace Netflix.Api;

internal static class SearchEndpoints
{
    public static void MapSearch(this WebApplication app)
    {
        app.MapGet("/api/search/suggestions", async (string? q, MovieSearch search,
            HttpContext context, CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var query = q?.Trim() ?? "";
            if (query.Length > 100)
            {
                return Results.Problem(statusCode: 400, title: "Enter at most 100 characters.");
            }
            return Results.Ok(query.Length == 0 ? [] : await search.SuggestAsync(query, cancellationToken));
        });

        app.MapGet("/api/search", async (string? q, string? after, int? limit, MovieSearch search,
            HttpContext context, CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var query = q?.Trim() ?? "";
            var length = limit ?? 12;
            if (query.Length is < 2 or > 100 || !query.Any(char.IsLetterOrDigit) || length is < 1 or > 48)
            {
                return Results.Problem(statusCode: 400, title: "Enter between 2 and 100 characters and a valid page size.");
            }

            var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(query)))[..16];
            (int, Guid)? cursor = null;
            if (after is not null)
            {
                var parts = after.Length <= 60 ? after.Split('.') : [];
                if (parts.Length != 3 || parts[0] != fingerprint
                    || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var score)
                    || !Guid.TryParseExact(parts[2], "N", out var id))
                {
                    return Results.Problem(statusCode: 400, title: "Invalid search cursor.");
                }
                cursor = (score, id);
            }

            var page = await search.FindAsync(query, length, cursor, cancellationToken);
            return Results.Ok(new
            {
                page.Items,
                NextCursor = page.Next is { } next
                    ? FormattableString.Invariant($"{fingerprint}.{next.Score}.{next.Id:N}")
                    : null
            });
        });
    }
}
