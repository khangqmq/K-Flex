BEGIN;

CREATE FUNCTION catalog.api_recommend_movies(uuid[], uuid[], integer)
RETURNS TABLE (id uuid, title text, release_year smallint, poster_path text, reason text)
LANGUAGE sql STABLE AS $$
    WITH shared_genres AS (
        SELECT candidate.movie_id, seed.movie_id AS source_id, seed.recency, count(*) AS overlap
        FROM unnest($1) WITH ORDINALITY AS seed(movie_id, recency)
        JOIN catalog.movies source ON source.id = seed.movie_id AND source.deleted_at IS NULL
        JOIN catalog.movie_genres genre ON genre.movie_id = source.id
        JOIN catalog.movie_genres candidate ON candidate.genre_id = genre.genre_id
        WHERE candidate.movie_id <> ALL($1) AND candidate.movie_id <> ALL($2)
        GROUP BY candidate.movie_id, seed.movie_id, seed.recency
    ), best_match AS (
        SELECT DISTINCT ON (movie_id) movie_id, source_id, recency, overlap
        FROM shared_genres ORDER BY movie_id, overlap DESC, recency
    ), popular AS (
        SELECT item.movie_id, item.rank
        FROM catalog.lists list JOIN catalog.list_items item ON item.list_id = list.id
        WHERE list.slug = 'tmdb-popular'
    )
    SELECT movie.id, movie.title, movie.release_year, movie.poster_path,
        CASE WHEN source.id IS NOT NULL THEN 'Because you watched ' || source.title
             WHEN popular.rank IS NOT NULL THEN 'Popular on TMDB'
             ELSE 'From the catalog'
        END
    FROM catalog.movies movie
    LEFT JOIN best_match match ON match.movie_id = movie.id
    LEFT JOIN catalog.movies source ON source.id = match.source_id
    LEFT JOIN popular ON popular.movie_id = movie.id
    WHERE movie.deleted_at IS NULL AND movie.id <> ALL($1) AND movie.id <> ALL($2)
    ORDER BY match.overlap DESC NULLS LAST, match.recency NULLS LAST,
        popular.rank NULLS LAST, movie.rating DESC NULLS LAST, movie.id
    LIMIT $3
$$;

COMMIT;
