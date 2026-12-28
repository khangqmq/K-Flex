BEGIN;

ALTER TABLE search.documents ADD COLUMN release_year smallint, ADD COLUMN poster_path text;
CREATE INDEX documents_overview_trgm_idx ON search.documents USING gin (overview gin_trgm_ops);

CREATE FUNCTION search.sync_movie_document() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'DELETE' THEN
        DELETE FROM search.documents WHERE movie_id = OLD.id;
        RETURN OLD;
    END IF;

    IF NEW.deleted_at IS NOT NULL THEN
        DELETE FROM search.documents WHERE movie_id = NEW.id;
    ELSE
        INSERT INTO search.documents (movie_id, title, overview, release_year, poster_path)
        VALUES (NEW.id, NEW.title, NEW.overview, NEW.release_year, NEW.poster_path)
        ON CONFLICT (movie_id) DO UPDATE SET
            title = EXCLUDED.title, overview = EXCLUDED.overview,
            release_year = EXCLUDED.release_year, poster_path = EXCLUDED.poster_path;
    END IF;
    RETURN NEW;
END;
$$;

CREATE TRIGGER movie_search_document_write
AFTER INSERT OR UPDATE OF title, overview, release_year, poster_path, deleted_at ON catalog.movies
FOR EACH ROW EXECUTE FUNCTION search.sync_movie_document();

CREATE TRIGGER movie_search_document_delete
BEFORE DELETE ON catalog.movies
FOR EACH ROW EXECUTE FUNCTION search.sync_movie_document();

DELETE FROM search.documents AS document USING catalog.movies AS movie
WHERE document.movie_id = movie.id AND movie.deleted_at IS NOT NULL;

INSERT INTO search.documents (movie_id, title, overview, release_year, poster_path)
SELECT id, title, overview, release_year, poster_path
FROM catalog.movies
WHERE deleted_at IS NULL
ON CONFLICT (movie_id) DO UPDATE SET
    title = EXCLUDED.title, overview = EXCLUDED.overview,
    release_year = EXCLUDED.release_year, poster_path = EXCLUDED.poster_path;

COMMIT;
