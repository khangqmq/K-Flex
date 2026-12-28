using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Netflix.Modules.Activity;
using Netflix.Modules.Catalog;
using Netflix.Modules.Identity;
using Npgsql;
using StackExchange.Redis;

namespace Netflix.Api;

internal static class ProfileEndpoints
{
    internal const string Path = "/api/profiles";
    private sealed record ProfileName(string? Name);
    private sealed record ProfileMovie(Guid Id, string Title, short? ReleaseYear, string? PosterPath, long? PositionMs);

    public static void MapProfiles(this WebApplication app)
    {
        var profiles = app.MapGroup(Path).RequireAuthorization().WithMetadata(new RequestSizeLimitAttribute(8192));
        profiles.MapGet("", async (ClaimsPrincipal user, ProfileStore store, CancellationToken cancellation) =>
            Results.Ok(await store.List(AccountId(user), null, cancellation)));
        profiles.MapPost("", Create);
        profiles.MapPatch("/{id:guid}", Rename);
        profiles.MapDelete("/{id:guid}", Delete);

        profiles.MapGet("/{id:guid}/my-list", (Guid id, string? after, int? limit, ClaimsPrincipal user,
            NpgsqlDataSource database, ProfileStore profiles, ActivityStore activity, CatalogReader catalog, ProgressBuffer progress,
            CancellationToken cancellation) =>
            ListActivity(id, after, limit, false, user, database, profiles, activity, catalog, progress, cancellation));
        profiles.MapGet("/{id:guid}/continue-watching", (Guid id, string? after, int? limit, ClaimsPrincipal user,
            NpgsqlDataSource database, ProfileStore profiles, ActivityStore activity, CatalogReader catalog, ProgressBuffer progress,
            CancellationToken cancellation) =>
            ListActivity(id, after, limit, true, user, database, profiles, activity, catalog, progress, cancellation));
        profiles.MapGet("/{id:guid}/recommendations", Recommendations);

        profiles.MapMethods("/{id:guid}/my-list/{movieId:guid}", ["PUT", "DELETE"], SaveMovie);
    }

    private static async Task<IResult> Create(ProfileName request, ClaimsPrincipal user, NpgsqlDataSource database,
        ProfileStore profiles, CancellationToken cancellation)
    {
        if (ValidateName(request) is not { } name)
            return InvalidName();

        var accountId = AccountId(user);
        await using var connection = await database.OpenConnectionAsync(cancellation);
        await using var transaction = await connection.BeginTransactionAsync(cancellation);
        if (!await profiles.LockAccount(transaction, accountId, cancellation))
            return Results.NotFound();
        if ((await profiles.List(accountId, transaction, cancellation)).Count >= 3)
            return Results.Problem(statusCode: 409, title: "An account can have up to three profiles.");

        var profile = await profiles.Create(transaction, accountId, name, cancellation);
        await transaction.CommitAsync(cancellation);
        return Results.Json(profile, statusCode: 201);
    }

    private static async Task<IResult> Rename(Guid id, ProfileName request, ClaimsPrincipal user, ProfileStore profiles,
        CancellationToken cancellation)
    {
        if (ValidateName(request) is not { } name)
            return InvalidName();
        var profile = await profiles.Rename(AccountId(user), id, name, cancellation);
        return profile is null ? Results.NotFound() : Results.Ok(profile);
    }

    private static async Task<IResult> Delete(Guid id, ClaimsPrincipal user, NpgsqlDataSource database,
        ProfileStore profiles, ActivityStore activity, CancellationToken cancellation)
    {
        var accountId = AccountId(user);
        await using var connection = await database.OpenConnectionAsync(cancellation);
        await using var transaction = await connection.BeginTransactionAsync(cancellation);
        // Lock the account first so creation and deletion share the same profile count.
        if (!await profiles.LockAccount(transaction, accountId, cancellation) ||
            !await profiles.LockProfile(transaction, accountId, id, deleting: true, cancellation))
            return Results.NotFound();
        if ((await profiles.List(accountId, transaction, cancellation)).Count <= 1)
            return Results.Problem(statusCode: 409, title: "Keep at least one profile.");

        await activity.DeleteProfileData(transaction, id, cancellation);
        await profiles.Delete(transaction, accountId, id, cancellation);
        await transaction.CommitAsync(cancellation);
        return Results.NoContent();
    }

    private static Task<IResult> ListActivity(Guid id, string? after, int? limit, bool watching, ClaimsPrincipal user,
        NpgsqlDataSource database, ProfileStore profiles, ActivityStore activity, CatalogReader catalog, ProgressBuffer progress,
        CancellationToken cancellation) =>
        WithProfile(id, user, database, profiles, cancellation, async transaction =>
        {
            var size = limit ?? 12;
            var cursor = ParseCursor(after, id, watching);
            if (size is < 1 or > 48 || (after is not null && cursor is null))
                return Results.Problem(statusCode: 400, title: "Invalid page size or cursor.");

            ProgressUpdate[] pending;
            try
            {
                pending = watching ? await progress.ForProfile(id) : [];
            }
            catch (RedisException)
            {
                return Results.Problem(statusCode: 503, title: "Playback progress is temporarily unavailable.");
            }
            var items = new List<ProfileMovie>();
            const int batchSize = 48;
            // shortcut: scan four batches per request, move visibility into the activity projection if retired titles make this common.
            for (var batch = 0; batch < 4; batch++)
            {
                var rows = await activity.List(transaction, id, watching, cursor, batchSize + 1, pending, cancellation);
                if (rows.Count == 0)
                    return Results.Ok(new { items, nextCursor = (string?)null });

                var page = rows.Take(batchSize).ToArray();
                var movies = await catalog.GetMoviesByIds(transaction, page.Select(row => row.MovieId).ToArray(), cancellation);
                foreach (var row in page)
                {
                    if (movies.TryGetValue(row.MovieId, out var movie))
                    {
                        if (items.Count == size)
                            return Results.Ok(new { items, nextCursor = FormatCursor(id, watching, cursor!) });
                        items.Add(new(movie.Id, movie.Title, movie.ReleaseYear, movie.PosterPath, row.PositionMs));
                    }
                    cursor = new(row.At, row.MovieId);
                }
                if (rows.Count <= batchSize)
                    return Results.Ok(new { items, nextCursor = (string?)null });
            }
            return Results.Ok(new { items, nextCursor = FormatCursor(id, watching, cursor!) });
        });

    private static async Task<IResult> Recommendations(Guid id, ClaimsPrincipal user, NpgsqlDataSource database,
        ProfileStore profiles, ActivityStore activity, ProgressBuffer progress, CancellationToken cancellation)
    {
        try
        {
            return await WithProfile(id, user, database, profiles, cancellation, async transaction =>
                Results.Ok(await activity.Recommendations(transaction, id, await progress.ForProfile(id), cancellation)));
        }
        catch (Exception error) when (error is RedisException or NpgsqlException)
        {
            return Results.Problem(statusCode: 503, title: "Recommendations are temporarily unavailable.");
        }
    }

    private static Task<IResult> SaveMovie(Guid id, Guid movieId, HttpRequest request, ClaimsPrincipal user,
        NpgsqlDataSource database, ProfileStore profiles, ActivityStore activity, CatalogReader catalog,
        CancellationToken cancellation) =>
        WithProfile(id, user, database, profiles, cancellation, async transaction =>
        {
            var add = HttpMethods.IsPut(request.Method);
            if (add && !await catalog.LockVisibleMovie(transaction, movieId, cancellation))
                return Results.NotFound();
            await activity.Save(transaction, id, movieId, add, cancellation);
            return Results.NoContent();
        });

    private static async Task<IResult> WithProfile(Guid id, ClaimsPrincipal user, NpgsqlDataSource database,
        ProfileStore profiles, CancellationToken cancellation, Func<NpgsqlTransaction, Task<IResult>> action)
    {
        await using var connection = await database.OpenConnectionAsync(cancellation);
        await using var transaction = await connection.BeginTransactionAsync(cancellation);
        if (!await profiles.LockProfile(transaction, AccountId(user), id, deleting: false, cancellation))
            return Results.NotFound();

        var result = await action(transaction);
        await transaction.CommitAsync(cancellation);
        return result;
    }

    private static Guid AccountId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static string? ValidateName(ProfileName request)
    {
        var name = request.Name?.Trim();
        return name is { Length: > 0 and <= 120 } && !name.Any(char.IsControl) && name.EnumerateRunes().Count() <= 60
            ? name
            : null;
    }

    private static IResult InvalidName() =>
        Results.Problem(statusCode: 400, title: "Enter a profile name between 1 and 60 characters.");

    private static string FormatCursor(Guid profileId, bool watching, ActivityCursor cursor) =>
        FormattableString.Invariant($"{profileId:N}.{(watching ? 1 : 0)}.{cursor.At.UtcTicks}.{cursor.MovieId:N}");

    private static ActivityCursor? ParseCursor(string? value, Guid profileId, bool watching)
    {
        var parts = value is { Length: <= 87 } ? value.Split('.') : [];
        return parts.Length == 4 && parts[0] == profileId.ToString("N") && parts[1] == (watching ? "1" : "0") &&
            long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) &&
            ticks >= 0 && ticks <= DateTime.MaxValue.Ticks && Guid.TryParseExact(parts[3], "N", out var id)
            ? new(new DateTimeOffset(ticks, TimeSpan.Zero), id)
            : null;
    }
}
