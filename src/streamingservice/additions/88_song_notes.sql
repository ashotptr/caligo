SET search_path TO streamingservice;

CREATE TABLE songnote (
  user_id integer NOT NULL,
  content_id integer NOT NULL,
  note varchar(2000) NOT NULL,
  updated_at timestamp NOT NULL,
  PRIMARY KEY (user_id, content_id),
  CONSTRAINT songnote_ibfk_1 FOREIGN KEY (user_id) REFERENCES "user" (user_id) ON DELETE CASCADE,
  CONSTRAINT songnote_ibfk_2 FOREIGN KEY (content_id) REFERENCES content (content_id) ON DELETE CASCADE
);

CREATE INDEX songnote_content_idx ON songnote (content_id);

CREATE TABLE commentmoment (
  comment_id integer NOT NULL,
  at_seconds real NOT NULL,
  PRIMARY KEY (comment_id),
  CONSTRAINT commentmoment_ibfk_1 FOREIGN KEY (comment_id) REFERENCES comment (comment_id) ON DELETE CASCADE,
  CONSTRAINT commentmoment_at_check CHECK (at_seconds >= 0)
);
