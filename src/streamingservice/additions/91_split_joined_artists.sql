SET search_path TO streamingservice;

DO $$
DECLARE
    joined record;
    part text;
    target integer;
    first_target integer;
BEGIN
    FOR joined IN
        SELECT artist_id, name FROM artist WHERE position(U&',\00A0' IN name) > 0 ORDER BY artist_id
    LOOP
        first_target := NULL;

        FOR part IN
            SELECT btrim(piece, U&' \00A0')
            FROM unnest(string_to_array(joined.name, U&',\00A0')) WITH ORDINALITY AS pieces(piece, position)
            ORDER BY position
        LOOP
            CONTINUE WHEN part = '';

            target := NULL;

            SELECT artist_id INTO target
            FROM artist
            WHERE lower(name) = lower(part) AND artist_id <> joined.artist_id
            ORDER BY artist_id
            LIMIT 1;

            IF target IS NULL THEN
                INSERT INTO artist (name) VALUES (left(part, 100)) RETURNING artist_id INTO target;
            END IF;

            first_target := coalesce(first_target, target);

            INSERT INTO songartist (song_id, artist_id, role)
            SELECT song_id, target, role FROM songartist WHERE artist_id = joined.artist_id
            ON CONFLICT DO NOTHING;

            INSERT INTO albumartist (album_id, artist_id)
            SELECT album_id, target FROM albumartist WHERE artist_id = joined.artist_id
            ON CONFLICT DO NOTHING;

            INSERT INTO singleartist (single_id, artist_id)
            SELECT single_id, target FROM singleartist WHERE artist_id = joined.artist_id
            ON CONFLICT DO NOTHING;
        END LOOP;

        IF first_target IS NOT NULL THEN
            UPDATE screenshotitem SET artist_id = first_target WHERE artist_id = joined.artist_id;
            DELETE FROM artist WHERE artist_id = joined.artist_id;
        END IF;
    END LOOP;
END $$;

INSERT INTO songartist (song_id, artist_id, role)
SELECT DISTINCT s.song_id, a.artist_id, 'featured'
FROM song s
JOIN content c ON c.content_id = s.content_id
CROSS JOIN LATERAL regexp_matches(c.title, '[\(\[]\s*(?:feat\.?|ft\.?|featuring)\s+([^\)\]]+)[\)\]]', 'gi') AS found(names)
CROSS JOIN LATERAL (
    SELECT btrim(found.names[1]) AS name
    UNION
    SELECT btrim(piece) FROM regexp_split_to_table(found.names[1], '\s*,\s*|\s+&\s+|\s+and\s+', 'i') AS piece
) AS featured
JOIN artist a ON lower(a.name) = lower(featured.name)
WHERE featured.name <> ''
  AND NOT EXISTS (SELECT 1 FROM songartist x WHERE x.song_id = s.song_id AND x.artist_id = a.artist_id)
ON CONFLICT DO NOTHING;
