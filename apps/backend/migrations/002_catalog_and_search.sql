BEGIN;

CREATE SCHEMA catalog;
CREATE SCHEMA search;
CREATE EXTENSION pg_trgm;

CREATE TABLE catalog.movies (
    id uuid PRIMARY KEY,
    tmdb_id bigint UNIQUE,
    title text NOT NULL,
    overview text NOT NULL,
    release_year smallint,
    rating numeric(3,1) CHECK (rating BETWEEN 0 AND 10),
    poster_path text,
    backdrop_path text,
    trailer_url text,
    attribution text NOT NULL,
    active_asset_id uuid,
    created_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
    deleted_at timestamptz
);
CREATE INDEX movies_visible_pagination_idx ON catalog.movies (created_at DESC, id DESC)
    WHERE deleted_at IS NULL;

CREATE TABLE catalog.genres (
    id uuid PRIMARY KEY,
    tmdb_id bigint UNIQUE,
    slug text NOT NULL UNIQUE,
    name text NOT NULL
);

CREATE TABLE catalog.movie_genres (
    movie_id uuid NOT NULL REFERENCES catalog.movies (id) ON DELETE CASCADE,
    genre_id uuid NOT NULL REFERENCES catalog.genres (id) ON DELETE CASCADE,
    PRIMARY KEY (movie_id, genre_id)
);
CREATE INDEX movie_genres_genre_idx ON catalog.movie_genres (genre_id, movie_id);

CREATE TABLE catalog.lists (
    id uuid PRIMARY KEY,
    slug text NOT NULL UNIQUE,
    title text NOT NULL,
    display_order integer NOT NULL,
    refreshed_at timestamptz
);
CREATE INDEX lists_order_idx ON catalog.lists (display_order, id);

CREATE TABLE catalog.list_items (
    list_id uuid NOT NULL REFERENCES catalog.lists (id) ON DELETE CASCADE,
    movie_id uuid NOT NULL REFERENCES catalog.movies (id) ON DELETE CASCADE,
    rank integer NOT NULL CHECK (rank > 0),
    PRIMARY KEY (list_id, movie_id),
    UNIQUE (list_id, rank)
);

CREATE TABLE search.documents (
    movie_id uuid PRIMARY KEY REFERENCES catalog.movies (id) ON DELETE RESTRICT,
    title text NOT NULL,
    overview text NOT NULL,
    fts tsvector GENERATED ALWAYS AS (
        setweight(to_tsvector('simple'::regconfig, title), 'A')
        || setweight(to_tsvector('simple'::regconfig, overview), 'B')
    ) STORED
);
CREATE INDEX documents_fts_idx ON search.documents USING gin (fts);
CREATE INDEX documents_title_trgm_idx ON search.documents USING gin (title gin_trgm_ops);

COMMIT;
