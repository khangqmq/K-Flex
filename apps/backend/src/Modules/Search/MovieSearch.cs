using Npgsql;
using NpgsqlTypes;

namespace Netflix.Modules.Search;

public sealed record MovieSearchItem(Guid Id, string Title, short? ReleaseYear, string? PosterPath);
public sealed record MovieSearchPage(IReadOnlyList<MovieSearchItem> Items, (int Score, Guid Id)? Next);

public sealed class MovieSearch(NpgsqlDataSource database)
{
    public async Task<IReadOnlyList<MovieSearchItem>> SuggestAsync(string query, CancellationToken cancellationToken)
    {
        // shortcut: scan for literal single-letter matches, revisit if catalog growth makes this slow.
        await using var command = database.CreateCommand("""
            SELECT movie_id, title, release_year, poster_path
            FROM search.documents
            WHERE strpos(lower(title), lower(@query)) > 0
            ORDER BY strpos(lower(title), lower(@query)), lower(title), movie_id
            LIMIT 8
            """);
        command.Parameters.AddWithValue("query", query);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var items = new List<MovieSearchItem>();
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(ReadItem(reader));
        }
        return items;
    }

    public async Task<MovieSearchPage> FindAsync(string query, int limit, (int Score, Guid Id)? after,
        CancellationToken cancellationToken)
    {
        await using var command = database.CreateCommand("""
            WITH words AS (SELECT plainto_tsquery('simple', @query) AS value),
            matches AS (
                SELECT movie_id, title, release_year, poster_path, round(1000000 * (
                    CASE WHEN lower(title) = lower(@query) THEN 4 ELSE 0 END
                    + 2 * greatest(similarity(title, @query), word_similarity(@query, title))
                    + ts_rank(fts, words.value)
                    + word_similarity(@query, overview)
                ))::integer AS score
                FROM search.documents CROSS JOIN words
                WHERE fts @@ words.value OR title % @query
                    OR @query <% title OR @query <% overview
            )
            SELECT movie_id, title, release_year, poster_path, score
            FROM matches
            WHERE @score IS NULL OR (score, movie_id) < (@score, @id)
            ORDER BY score DESC, movie_id DESC
            LIMIT @take
            """);
        command.Parameters.AddWithValue("query", query);
        command.Parameters.AddWithValue("score", NpgsqlDbType.Integer, (object?)after?.Score ?? DBNull.Value);
        command.Parameters.AddWithValue("id", NpgsqlDbType.Uuid, (object?)after?.Id ?? DBNull.Value);
        command.Parameters.AddWithValue("take", limit + 1);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var items = new List<MovieSearchItem>();
        (int Score, Guid Id)? last = null;
        while (items.Count < limit && await reader.ReadAsync(cancellationToken))
        {
            var item = ReadItem(reader);
            items.Add(item);
            last = (reader.GetInt32(4), item.Id);
        }
        var hasMore = items.Count == limit && await reader.ReadAsync(cancellationToken);
        return new MovieSearchPage(items, hasMore ? last : null);
    }

    private static MovieSearchItem ReadItem(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1),
        reader.IsDBNull(2) ? null : reader.GetInt16(2),
        reader.IsDBNull(3) ? null : reader.GetString(3));
}
