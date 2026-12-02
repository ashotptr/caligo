SET search_path TO streamingservice;

CREATE TABLE collectionshare (
  collection_id integer NOT NULL,
  token varchar(32) NOT NULL,
  shared_at timestamp NOT NULL,
  PRIMARY KEY (collection_id),
  CONSTRAINT collectionshare_token UNIQUE (token),
  CONSTRAINT collectionshare_ibfk_1 FOREIGN KEY (collection_id) REFERENCES collection (collection_id) ON DELETE CASCADE
);
