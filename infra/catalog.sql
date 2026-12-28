BEGIN;

CREATE TEMP TABLE catalog_seed ON COMMIT DROP AS
SELECT id::uuid, slug, title, year::smallint, overview, trailer, genres, content_type
FROM (VALUES
    ('f86ec37e-035d-4bac-b0fb-637ce5ccbc75', 'sintel', 'Sintel', 2010,
     'After losing a young dragon she rescued, a lone traveler journeys through frozen mountains to find it.',
     'https://www.youtube.com/watch?v=HOfdboHvshg', ARRAY['animation','fantasy','adventure'], 'movie'),
    ('d703f11c-2991-40e8-897a-f2690514b1ca', 'spring', 'Spring', 2019,
     'A shepherd and her dog brave a mountain forest to wake the ancient spirits that bring spring.',
     NULL, ARRAY['animation','fantasy','adventure'], 'movie'),
    ('36124f4d-9277-4563-94e8-90651bd8ba47', 'tears-of-steel', 'Tears of Steel', 2012,
     'In a future Amsterdam threatened by robots, a small team attempts to rewrite a moment from the past.',
     'https://mango.blender.org/production/tears-of-steel-teaser/', ARRAY['sci-fi'], 'movie'),
    ('8f66d498-6dc5-4c36-9e4f-754f1474b617', 'big-buck-bunny', 'Big Buck Bunny', 2008,
     'A gentle giant of a rabbit has finally had enough of the forest bullies and plans a cartoon-style comeback.',
     'https://peach.blender.org/trailer-page/', ARRAY['animation','comedy'], 'movie'),
    ('bd22f9bd-fa33-4023-aa3c-9765392768ea', 'elephants-dream', 'Elephants Dream', 2006,
     'Two companions explore a vast machine, each seeing something very different in the world around them.',
     NULL, ARRAY['animation','sci-fi'], 'movie'),
    ('c6b6d6ef-57aa-4b84-bc5d-f93cbb6d427d', 'cosmos-laundromat', 'Cosmos Laundromat', 2015,
     'An unhappy sheep meets an eccentric stranger and is swept from a remote island into an unexpected adventure.',
     NULL, ARRAY['animation','fantasy','comedy'], 'movie'),
    ('be0f1948-19ad-41b5-983e-468e806e0187', 'caminandes', 'Caminandes', 2013,
     'In this series of animated shorts, a determined llama named Koro gets into scrapes around Patagonia.',
     NULL, ARRAY['animation','comedy','adventure'], 'series'),
    ('6ab2ff03-99b5-439e-b5cf-98551497e30b', 'singularity', 'Singularity', 2026,
     'A small creature loses its icy home and takes shelter among luminous beings in an unfamiliar corner of space.',
     NULL, ARRAY['animation','sci-fi','adventure'], 'movie'),
    ('298f55f1-ff26-4a45-9944-0afe40e47158', 'wing-it', 'Wing It!', 2023,
     'A would-be pilot interrupts a cautious engineer, sending the unlikely pair aloft in a runaway spacecraft.',
     NULL, ARRAY['animation','comedy','adventure'], 'movie'),
    ('677b5ba2-8f20-4d64-ba62-b634632df053', 'charge', 'Charge', 2022,
     'A man scavenging for power in a depleted city breaks into a battery plant and crosses paths with its security droid.',
     NULL, ARRAY['animation','sci-fi','action'], 'movie'),
    ('49ce077b-a0aa-4654-afb3-c4e31910312f', 'sprite-fright', 'Sprite Fright', 2021,
     'A group of teenagers ventures into an English woodland, where an encounter with mushroom creatures takes a sinister turn.',
     NULL, ARRAY['animation','horror','comedy'], 'movie'),
    ('3b6e2b3f-4631-48bd-a62c-178ef7a6d77d', 'coffee-run', 'Coffee Run', 2020,
     'A young woman races through scenes from her former relationship as memories spill into her caffeine-fueled day.',
     NULL, ARRAY['animation','drama'], 'movie'),
    ('d32eb6a4-77b5-41e8-bb8d-ba7bdd541f2a', 'hero', 'Hero', 2018,
     'A young protagonist faces a test of courage in a hand-drawn adventure that asks what makes a hero.',
     NULL, ARRAY['animation','adventure'], 'movie'),
    ('922daabc-a80e-4765-b294-f4420bb8862a', 'the-daily-dweebs', 'The Daily Dweebs', 2017,
     'Dixey, a pet dog in a mid-century suburb, goes through a whirlwind of emotions in this animated short.',
     NULL, ARRAY['animation','comedy'], 'movie'),
    ('9b48ccfe-041d-4170-9b4b-62fb8498e79f', 'caminandes-gran-dillama', 'Caminandes: Gran Dillama', 2013,
     'Koro spots a tasty snack across a fence and discovers that getting to it will take some ingenuity.',
     NULL, ARRAY['animation','comedy','adventure'], 'movie'),
    ('5813ffef-3ed3-427a-b39a-485c4e900fa8', 'glass-half', 'Glass Half', 2015,
     'Two visitors in an art gallery disagree about what they are seeing and try to make their case without words.',
     NULL, ARRAY['animation','comedy'], 'movie'),
    ('d44a6295-2c18-40fa-9e3a-3ff57f679512', 'caminandes-llamigos', 'Caminandes: Llamigos', 2016,
     'In the Patagonian winter, Koro and a penguin named Oti compete for a single berry.',
     NULL, ARRAY['animation','comedy','adventure'], 'movie')
) AS seed(id, slug, title, year, overview, trailer, genres, content_type);

ALTER TABLE catalog_seed
    ADD COLUMN country_code text NOT NULL DEFAULT 'NL',
    ADD COLUMN attribution text NOT NULL DEFAULT 'Copyright Blender Foundation / Blender Studio',
    ADD COLUMN source_url text NOT NULL DEFAULT 'https://studio.blender.org/films/';

UPDATE catalog_seed SET country_code = 'ES' WHERE slug = 'hero';

INSERT INTO catalog_seed (id, slug, title, year, overview, genres, content_type, country_code, attribution, source_url)
SELECT id::uuid, slug, title, year, overview, genres, 'movie', 'US', attribution, source_url
FROM (VALUES
    ('1a436e77-5b24-475f-9a87-6b0c7be40333', 'great-train-robbery', 'The Great Train Robbery', 1903,
     'A band of outlaws holds up a train, flees with the loot and finds a posse on its trail.',
     ARRAY['silent','western','action'], 'Edison Manufacturing Co. | Library of Congress; poster via Wikimedia Commons.',
     'https://www.loc.gov/item/00694220/'),
    ('7de9b53d-2454-4568-bdf9-9bf99fc6015c', 'may-irwin-kiss', 'The Kiss', 1896,
     'May Irwin and John C. Rice recreate a brief romantic moment from a popular stage comedy.',
     ARRAY['silent','romance'], 'Edison Manufacturing Co. | Film and still courtesy of the Library of Congress.',
     'https://www.loc.gov/item/00694131/'),
    ('b2d61197-89f2-4e98-9871-65887246e5b6', 'enchanted-drawing', 'The Enchanted Drawing', 1900,
     'A cartoonist sketches a face, a bottle and a glass, then seemingly lifts the objects off the page.',
     ARRAY['silent','fantasy','comedy'], 'J. Stuart Blackton | Library of Congress; still via Wikimedia Commons.',
     'https://www.loc.gov/item/00694004/'),
    ('67663f04-e7e3-4bb8-85fc-6d346f3a5d5e', 'humorous-phases', 'Humorous Phases of Funny Faces', 1906,
     'Chalk faces change their expressions as drawn characters come to life on a blackboard.',
     ARRAY['silent','animation','comedy'], 'J. Stuart Blackton | Library of Congress; still via Wikimedia Commons.',
     'https://www.loc.gov/item/00694006/'),
    ('ba3b1aaf-d8ca-4ef4-abbd-28218502540c', 'gertie-the-dinosaur', 'Gertie the Dinosaur', 1914,
     'Winsor McCay introduces a mischievous animated dinosaur whose idea of a performance includes eating a tree.',
     ARRAY['silent','animation','comedy'], 'Winsor McCay | Production drawing courtesy of the Library of Congress.',
     'https://www.loc.gov/item/2006640653/'),
    ('452aa391-79ff-415b-9bc7-729b2943991a', 'dinosaur-missing-link', 'The Dinosaur and the Missing Link', 1917,
     'Prehistoric rivals compete for a young woman''s attention while a wandering dinosaur complicates their plans.',
     ARRAY['silent','animation','comedy'], 'Willis O''Brien | Library of Congress; still via Wikimedia Commons.',
     'https://www.loc.gov/item/00694020/'),
    ('2e10e9da-f0fc-4e7e-87a4-d676bdbed67f', 'rarebit-fiend', 'Dream of a Rarebit Fiend', 1906,
     'A late meal sends a diner into a night of strange visions, moving furniture and mischievous visitors.',
     ARRAY['silent','fantasy','comedy'], 'Edwin S. Porter | Library of Congress; still via Wikimedia Commons.',
     'https://www.loc.gov/static/programs/national-film-preservation-board/documents/dream_rarebit.pdf'),
    ('75fdc897-8828-46ea-8c8d-403ddf217fed', 'fun-in-a-bakery-shop', 'Fun in a Bakery Shop', 1902,
     'A baker begins sculpting faces out of dough and turns a shift at the bakery into a comic routine.',
     ARRAY['silent','animation','comedy'], 'Edwin S. Porter | Library of Congress; still via Wikimedia Commons.',
     'https://www.loc.gov/item/00694005/'),
    ('5c360b2d-8da0-4b67-b9da-aa88d495c6e4', 'little-nemo', 'Little Nemo', 1911,
     'A cartoonist makes a bet that his drawings can move, then lets Nemo and his friends loose in an animated world.',
     ARRAY['silent','animation','fantasy'], 'Winsor McCay | Library of Congress; still via Wikimedia Commons.',
     'https://blogs.loc.gov/now-see-hear/2018/12/reading-the-film-registry-little-nemo-1911/'),
    ('dbeac060-e56a-491f-861d-a7a39beb67b7', 'how-a-mosquito-operates', 'How a Mosquito Operates', 1912,
     'A determined mosquito follows a man home and repeatedly interrupts his sleep in this early animated short.',
     ARRAY['silent','animation','comedy'], 'Winsor McCay | Library of Congress; still via Wikimedia Commons.',
     'https://wwws.loc.gov/rr/mopic/findaid/animate.html')
) AS archive(id, slug, title, year, overview, genres, attribution, source_url);

INSERT INTO catalog.movies AS existing (id, title, overview, release_year, poster_path, backdrop_path, trailer_url, attribution, content_type, source_url)
SELECT id, title, overview, year, '/catalog/' || slug || '.webp', '/catalog/' || slug || '.webp',
       trailer, attribution, content_type, source_url
FROM catalog_seed
ON CONFLICT (id) DO UPDATE SET
    title = CASE WHEN existing.editorial_override THEN existing.title ELSE EXCLUDED.title END,
    overview = CASE WHEN existing.editorial_override THEN existing.overview ELSE EXCLUDED.overview END,
    release_year = EXCLUDED.release_year,
    poster_path = EXCLUDED.poster_path, backdrop_path = EXCLUDED.backdrop_path,
    trailer_url = EXCLUDED.trailer_url, attribution = EXCLUDED.attribution,
    content_type = EXCLUDED.content_type, source_url = EXCLUDED.source_url, updated_at = CURRENT_TIMESTAMP;

INSERT INTO catalog.countries (code, name) VALUES ('NL', 'Netherlands'), ('ES', 'Spain'), ('US', 'United States')
ON CONFLICT (code) DO NOTHING;

INSERT INTO catalog.movie_countries (movie_id, country_code)
SELECT id, country_code FROM catalog_seed
ON CONFLICT DO NOTHING;

INSERT INTO catalog.genres (id, slug, name) VALUES
    (gen_random_uuid(), 'adventure', 'Adventure'), (gen_random_uuid(), 'animation', 'Animation'),
    (gen_random_uuid(), 'comedy', 'Comedy'), (gen_random_uuid(), 'fantasy', 'Fantasy'),
    (gen_random_uuid(), 'sci-fi', 'Sci-fi'), (gen_random_uuid(), 'action', 'Action'),
    (gen_random_uuid(), 'drama', 'Drama'), (gen_random_uuid(), 'horror', 'Horror'),
    (gen_random_uuid(), 'silent', 'Silent'), (gen_random_uuid(), 'western', 'Western'),
    (gen_random_uuid(), 'romance', 'Romance')
ON CONFLICT (slug) DO NOTHING;

INSERT INTO catalog.movie_genres (movie_id, genre_id)
SELECT seed.id, genre.id FROM catalog_seed seed JOIN catalog.genres genre ON genre.slug = ANY(seed.genres)
ON CONFLICT DO NOTHING;

INSERT INTO catalog.lists (id, slug, title, display_order) VALUES
    (gen_random_uuid(), 'featured', 'Featured films', 1),
    (gen_random_uuid(), 'open-animation', 'Open animation', 2)
ON CONFLICT (slug) DO UPDATE SET title = EXCLUDED.title, display_order = EXCLUDED.display_order;

DELETE FROM catalog.list_items
WHERE list_id IN (SELECT id FROM catalog.lists WHERE slug IN ('featured', 'open-animation'));

INSERT INTO catalog.list_items (list_id, movie_id, rank)
SELECT list.id, seed.id, lineup.rank
FROM (VALUES
    ('featured','sintel',1), ('featured','spring',2), ('featured','tears-of-steel',3), ('featured','big-buck-bunny',4),
    ('open-animation','cosmos-laundromat',1), ('open-animation','elephants-dream',2),
    ('open-animation','big-buck-bunny',3), ('open-animation','spring',4)
) AS lineup(list_slug, movie_slug, rank)
JOIN catalog.lists list ON list.slug = lineup.list_slug
JOIN catalog_seed seed ON seed.slug = lineup.movie_slug;

COMMIT;
