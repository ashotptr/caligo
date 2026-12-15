SET search_path TO streamingservice;

CREATE TABLE songplays (
  song_id integer NOT NULL REFERENCES song (song_id) ON DELETE CASCADE,
  plays bigint,
  listeners bigint,
  checked_at timestamp NOT NULL,
  PRIMARY KEY (song_id)
);

CREATE INDEX songplays_checked_idx ON songplays (checked_at);

CREATE TABLE releasefacts (
  kind varchar(10) NOT NULL,
  release_id integer NOT NULL,
  found boolean NOT NULL,
  checked_at timestamp NOT NULL,
  PRIMARY KEY (kind, release_id)
);
