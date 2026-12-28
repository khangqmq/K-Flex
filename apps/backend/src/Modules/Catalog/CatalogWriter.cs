using Npgsql;
using NpgsqlTypes;

namespace Netflix.Modules.Catalog;

public sealed record TmdbMovie(long TmdbId, string Title, string Overview, short? Year, decimal? Rating,
    string? Poster, string? Backdrop, string? Trailer, Genre[] Genres, Country[] Countries);

public sealed class CatalogWriter(NpgsqlDataSource database)
{
    public async Task<bool> EditAsync(Guid id, string title, string overview, CancellationToken cancellation)
    {
        await using var command = database.CreateCommand("""
            UPDATE catalog.movies
            SET title = $2, overview = $3, editorial_override = true, updated_at = now()
            WHERE id = $1 AND deleted_at IS NULL
            """);
        command.Parameters.AddWithValue(id);
        command.Parameters.AddWithValue(title);
        command.Parameters.AddWithValue(overview);
        return await command.ExecuteNonQueryAsync(cancellation) == 1;
    }

    public async Task ReplacePopularAsync(NpgsqlTransaction transaction, IReadOnlyList<TmdbMovie> movies,
        CancellationToken cancellation)
    {
        await using var list = new NpgsqlCommand("""
            INSERT INTO catalog.lists (id, slug, title, display_order, refreshed_at)
            VALUES (gen_random_uuid(), 'tmdb-popular', 'Popular on TMDB', 30, now())
            ON CONFLICT (slug) DO UPDATE SET refreshed_at = now()
            RETURNING id
            """, transaction.Connection, transaction);
        var listId = (Guid)(await list.ExecuteScalarAsync(cancellation))!;
        await using var clear = new NpgsqlCommand("""
            DELETE FROM catalog.list_items WHERE list_id = $1
            """, transaction.Connection, transaction);
        clear.Parameters.AddWithValue(listId);
        await clear.ExecuteNonQueryAsync(cancellation);

        var rank = 0;
        foreach (var movie in movies)
        {
            if (await UpsertMovie(transaction, movie, cancellation) is not { } movieId)
                continue;

            var genreSlugs = movie.Genres.Select(genre => genre.Slug).ToArray();
            var countryCodes = movie.Countries.Select(country => country.Code).ToArray();
            await using var batch = new NpgsqlBatch(transaction.Connection, transaction);
            Add(batch, """
                INSERT INTO catalog.genres (id, slug, name)
                SELECT gen_random_uuid(), slug, name FROM unnest($1::text[], $2::text[]) AS genre(slug, name)
                ON CONFLICT (slug) DO NOTHING
                """, genreSlugs, movie.Genres.Select(genre => genre.Name).ToArray());
            Add(batch, "DELETE FROM catalog.movie_genres WHERE movie_id = $1", movieId);
            Add(batch, """
                INSERT INTO catalog.movie_genres (movie_id, genre_id)
                SELECT $1, id FROM catalog.genres WHERE slug = ANY($2)
                """, movieId, genreSlugs);
            Add(batch, """
                INSERT INTO catalog.countries (code, name)
                SELECT code, name FROM unnest($1::text[], $2::text[]) AS country(code, name)
                ON CONFLICT (code) DO NOTHING
                """, countryCodes, movie.Countries.Select(country => country.Name).ToArray());
            Add(batch, "DELETE FROM catalog.movie_countries WHERE movie_id = $1", movieId);
            Add(batch, """
                INSERT INTO catalog.movie_countries (movie_id, country_code)
                SELECT $1, code FROM catalog.countries WHERE code = ANY($2)
                """, movieId, countryCodes);
            Add(batch, "INSERT INTO catalog.list_items (list_id, movie_id, rank) VALUES ($1, $2, $3)",
                listId, movieId, ++rank);
            await batch.ExecuteNonQueryAsync(cancellation);
        }
    }

    private static async Task<Guid?> UpsertMovie(NpgsqlTransaction transaction, TmdbMovie movie,
        CancellationToken cancellation)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO catalog.movies AS existing
                (id, tmdb_id, title, overview, release_year, rating, poster_path, backdrop_path, trailer_url, attribution, source_url)
            VALUES (gen_random_uuid(), $1, $2, $3, $4, $5, $6, $7, $8, 'Metadata and images from TMDB', $9)
            ON CONFLICT (tmdb_id) DO UPDATE SET
                title = CASE WHEN existing.editorial_override THEN existing.title ELSE EXCLUDED.title END,
                overview = CASE WHEN existing.editorial_override THEN existing.overview ELSE EXCLUDED.overview END,
                release_year = EXCLUDED.release_year, rating = EXCLUDED.rating, poster_path = EXCLUDED.poster_path,
                backdrop_path = EXCLUDED.backdrop_path, trailer_url = EXCLUDED.trailer_url, source_url = EXCLUDED.source_url,
                updated_at = now()
            WHERE existing.deleted_at IS NULL AND existing.content_type = 'movie'
            RETURNING id
            """, transaction.Connection, transaction);
        command.Parameters.AddWithValue(movie.TmdbId);
        command.Parameters.AddWithValue(movie.Title);
        command.Parameters.AddWithValue(movie.Overview);
        command.Parameters.AddWithValue(NpgsqlDbType.Smallint, (object?)movie.Year ?? DBNull.Value);
        command.Parameters.AddWithValue(NpgsqlDbType.Numeric, (object?)movie.Rating ?? DBNull.Value);
        command.Parameters.AddWithValue(NpgsqlDbType.Text, (object?)movie.Poster ?? DBNull.Value);
        command.Parameters.AddWithValue(NpgsqlDbType.Text, (object?)movie.Backdrop ?? DBNull.Value);
        command.Parameters.AddWithValue(NpgsqlDbType.Text, (object?)movie.Trailer ?? DBNull.Value);
        command.Parameters.AddWithValue($"https://www.themoviedb.org/movie/{movie.TmdbId}");
        return await command.ExecuteScalarAsync(cancellation) as Guid?;
    }

    private static void Add(NpgsqlBatch batch, string sql, params object[] values)
    {
        var command = new NpgsqlBatchCommand(sql);
        foreach (var value in values)
            command.Parameters.AddWithValue(value);
        batch.BatchCommands.Add(command);
    }
}
