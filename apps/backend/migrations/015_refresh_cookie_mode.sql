ALTER TABLE identity.refresh_families
    ADD COLUMN remember_me boolean NOT NULL DEFAULT false;

UPDATE identity.refresh_families SET remember_me = true
WHERE expires_at - created_at > interval '1 day';
