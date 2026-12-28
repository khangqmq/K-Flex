BEGIN;

ALTER TABLE catalog.movies ADD COLUMN content_type text NOT NULL DEFAULT 'movie'
    CHECK (content_type IN ('movie', 'series'));

CREATE TABLE catalog.countries (
    code text PRIMARY KEY CHECK (code ~ '^[A-Z]{2}$'),
    name text NOT NULL
);

CREATE TABLE catalog.movie_countries (
    movie_id uuid NOT NULL REFERENCES catalog.movies (id) ON DELETE CASCADE,
    country_code text NOT NULL REFERENCES catalog.countries (code) ON DELETE CASCADE,
    PRIMARY KEY (movie_id, country_code)
);

CREATE INDEX movie_countries_country_idx ON catalog.movie_countries (country_code, movie_id);
CREATE INDEX movies_type_page_idx ON catalog.movies (content_type, id) WHERE deleted_at IS NULL;
CREATE INDEX movies_release_year_page_idx ON catalog.movies (release_year, id)
    WHERE deleted_at IS NULL AND release_year IS NOT NULL;

COMMIT;
