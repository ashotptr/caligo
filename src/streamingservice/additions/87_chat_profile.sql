SET search_path TO streamingservice;

CREATE TABLE chatprofile (
  user_id integer NOT NULL,
  avatar varchar(64) NOT NULL,
  updated_at timestamp NOT NULL,
  PRIMARY KEY (user_id),
  CONSTRAINT chatprofile_ibfk_1 FOREIGN KEY (user_id) REFERENCES "user" (user_id) ON DELETE CASCADE
);
