using Npgsql;
using NpgsqlTypes;

namespace Netflix.Modules.Catalog;

public sealed class CatalogReader(NpgsqlDataSource database)
{
    private const string MovieFields =
        "m.id, m.title, m.overview, m.release_year, m.rating, m.poster_path, m.backdrop_path";
    private const string GenresQuery = "SELECT slug, name FROM catalog.genres ORDER BY name, slug LIMIT 50";

    public async Task<Dictionary<Guid, MovieSummary>> GetMoviesByIds(NpgsqlTransaction transaction, Guid[] ids,
        CancellationToken cancellation)
    {
        await using var command = new NpgsqlCommand($"""
            SELECT {MovieFields} FROM catalog.movies m WHERE m.id = ANY($1) AND m.deleted_at IS NULL
            """, transaction.Connection, transaction);
        command.Parameters.AddWithValue(ids);
        await using var reader = await command.ExecuteReaderAsync(cancellation);
        var movies = new Dictionary<Guid, MovieSummary>();
        while (await reader.ReadAsync(cancellation))
        {
            var movie = ReadMovie(reader);
            movies.Add(movie.Id, movie);
        }
        return movies;
    }

    public async Task<bool> LockVisibleMovie(NpgsqlTransaction transaction, Guid id, CancellationToken cancellation)
    {
        await using var command = new NpgsqlCommand("""
            SELECT 1 FROM catalog.movies WHERE id = $1 AND deleted_at IS NULL FOR SHARE
            """, transaction.Connection, transaction);
        command.Parameters.AddWithValue(id);
        return await command.ExecuteScalarAsync(cancellation) is not null;
    }

    public async Task<CatalogHome> GetHomeAsync(CancellationToken cancellationToken)
    {
        var genres = new List<Genre>();
        await using (var command = database.CreateCommand(GenresQuery))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                genres.Add(new Genre(reader.GetString(0), reader.GetString(1)));
            }
        }

        await using var rowsCommand = database.CreateCommand($"""
            SELECT {MovieFields}, l.slug, l.title
            FROM (SELECT id, slug, title, display_order FROM catalog.lists
                  ORDER BY display_order, id LIMIT 12) l
            CROSS JOIN LATERAL (
                SELECT m.*, item.rank
                FROM catalog.list_items item
                JOIN catalog.movies m ON m.id = item.movie_id
                WHERE item.list_id = l.id AND m.deleted_at IS NULL
                ORDER BY item.rank LIMIT 8
            ) m
            ORDER BY l.display_order, l.id, m.rank
            """);
        await using var rowsReader = await rowsCommand.ExecuteReaderAsync(cancellationToken);
        var rows = new List<MovieRow>();
        var currentMovies = new List<MovieSummary>();
        while (await rowsReader.ReadAsync(cancellationToken))
        {
            var slug = rowsReader.GetString(7);
            if (rows.Count == 0 || rows[^1].Slug != slug)
            {
                currentMovies = [];
                rows.Add(new MovieRow(slug, rowsReader.GetString(8), currentMovies));
            }
            currentMovies.Add(ReadMovie(rowsReader));
        }
        return new CatalogHome(genres, rows);
    }

    public async Task<CatalogFilters> GetFiltersAsync(CancellationToken cancellationToken)
    {
        await using var batch = database.CreateBatch();
        batch.BatchCommands.Add(new NpgsqlBatchCommand(GenresQuery));
        batch.BatchCommands.Add(new NpgsqlBatchCommand("""
            SELECT c.code, c.name FROM catalog.countries c
            WHERE EXISTS (
                SELECT 1 FROM catalog.movie_countries mc
                JOIN catalog.movies m ON m.id = mc.movie_id
                WHERE mc.country_code = c.code AND m.deleted_at IS NULL
            )
            ORDER BY c.name, c.code
            """));
        batch.BatchCommands.Add(new NpgsqlBatchCommand("""
            SELECT DISTINCT release_year FROM catalog.movies
            WHERE deleted_at IS NULL AND release_year IS NOT NULL
            ORDER BY release_year DESC
            """));
        await using var reader = await batch.ExecuteReaderAsync(cancellationToken);
        var genres = new List<Genre>();
        while (await reader.ReadAsync(cancellationToken))
        {
            genres.Add(new Genre(reader.GetString(0), reader.GetString(1)));
        }
        await reader.NextResultAsync(cancellationToken);
        var countries = new List<Country>();
        while (await reader.ReadAsync(cancellationToken))
        {
            countries.Add(new Country(reader.GetString(0), reader.GetString(1)));
        }
        await reader.NextResultAsync(cancellationToken);
        var years = new List<short>();
        while (await reader.ReadAsync(cancellationToken))
        {
            years.Add(reader.GetInt16(0));
        }
        return new CatalogFilters(genres, countries, years);
    }

    public async Task<MoviePage> GetMoviesAsync(MovieFilter filter, Guid? after, int limit, CancellationToken cancellationToken)
    {
        await using var command = database.CreateCommand($"""
            SELECT {MovieFields} FROM catalog.movies m
            WHERE m.deleted_at IS NULL AND (@after IS NULL OR m.id > @after)
                AND (@type IS NULL OR m.content_type = @type)
                AND (@year IS NULL OR m.release_year = @year)
                AND (@genre IS NULL OR EXISTS (
                    SELECT 1 FROM catalog.movie_genres mg
                    JOIN catalog.genres g ON g.id = mg.genre_id
                    WHERE mg.movie_id = m.id AND g.slug = @genre
                ))
                AND (@country IS NULL OR EXISTS (
                    SELECT 1 FROM catalog.movie_countries mc
                    WHERE mc.movie_id = m.id AND mc.country_code = @country
                ))
            ORDER BY m.id LIMIT @take
            """);
        command.Parameters.AddWithValue("after", NpgsqlDbType.Uuid, (object?)after ?? DBNull.Value);
        command.Parameters.AddWithValue("take", limit + 1);
        command.Parameters.AddWithValue("genre", NpgsqlDbType.Text, (object?)filter.Genre ?? DBNull.Value);
        command.Parameters.AddWithValue("type", NpgsqlDbType.Text, (object?)filter.Type ?? DBNull.Value);
        command.Parameters.AddWithValue("country", NpgsqlDbType.Text, (object?)filter.Country ?? DBNull.Value);
        command.Parameters.AddWithValue("year", NpgsqlDbType.Smallint, (object?)filter.Year ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var movies = new List<MovieSummary>();
        while (movies.Count < limit && await reader.ReadAsync(cancellationToken))
        {
            movies.Add(ReadMovie(reader));
        }
        var hasMore = movies.Count == limit && await reader.ReadAsync(cancellationToken);
        return new MoviePage(movies, hasMore ? movies[^1].Id : null);
    }

    public async Task<MovieDetails?> GetMovieAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var command = database.CreateCommand($"""
            SELECT {MovieFields}, m.attribution, m.trailer_url, m.active_asset_id IS NOT NULL,
                   g.slug, g.name, m.content_type, m.source_url, countries.codes, countries.names
            FROM catalog.movies m
            LEFT JOIN catalog.movie_genres mg ON mg.movie_id = m.id
            LEFT JOIN catalog.genres g ON g.id = mg.genre_id
            LEFT JOIN LATERAL (
                SELECT array_agg(c.code ORDER BY c.name, c.code) AS codes,
                    array_agg(c.name ORDER BY c.name, c.code) AS names
                FROM catalog.movie_countries mc JOIN catalog.countries c ON c.code = mc.country_code
                WHERE mc.movie_id = m.id
            ) countries ON true
            WHERE m.id = $1 AND m.deleted_at IS NULL
            ORDER BY g.name, g.slug
            """);
        command.Parameters.AddWithValue(id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }
        var genres = new List<Genre>();
        var codes = reader.GetOrdinal("codes");
        var countries = reader.IsDBNull(codes) ? [] : reader.GetFieldValue<string[]>(codes)
            .Zip(reader.GetFieldValue<string[]>(reader.GetOrdinal("names")), (code, name) => new Country(code, name)).ToArray();
        var detail = new MovieDetails(ReadMovie(reader), reader.GetString(7), ReadText(reader, 8),
            reader.GetBoolean(9), genres, reader.GetString(reader.GetOrdinal("content_type")), countries,
            ReadText(reader, reader.GetOrdinal("source_url")));
        do
        {
            if (!reader.IsDBNull(10))
            {
                genres.Add(new Genre(reader.GetString(10), reader.GetString(11)));
            }
        } while (await reader.ReadAsync(cancellationToken));
        return detail;
    }

    private static MovieSummary ReadMovie(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
        reader.IsDBNull(3) ? null : reader.GetInt16(3),
        reader.IsDBNull(4) ? null : reader.GetDecimal(4),
        ReadText(reader, 5), ReadText(reader, 6));

    private static string? ReadText(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
}
