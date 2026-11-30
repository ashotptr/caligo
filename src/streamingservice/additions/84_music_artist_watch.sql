SET search_path TO streamingservice;

CREATE TABLE musicartistwatch (
  artist_id integer NOT NULL,
  spotify_artist_id varchar(64) DEFAULT NULL,
  enabled boolean NOT NULL DEFAULT true,
  watching_since date DEFAULT NULL,
  last_checked_at timestamp DEFAULT NULL,
  last_found text,
  message text,
  PRIMARY KEY (artist_id),
  CONSTRAINT musicartistwatch_ibfk_1 FOREIGN KEY (artist_id) REFERENCES artist (artist_id) ON DELETE CASCADE
);
