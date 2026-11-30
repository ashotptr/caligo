SET search_path TO streamingservice;

CREATE TABLE musiclicence (
  content_id integer NOT NULL,
  licence_name varchar(120) NOT NULL,
  licence_url varchar(500) DEFAULT NULL,
  attribution varchar(500) DEFAULT NULL,
  source_name varchar(120) DEFAULT NULL,
  source_url varchar(500) DEFAULT NULL,
  updated_at timestamp NOT NULL,
  PRIMARY KEY (content_id),
  CONSTRAINT musiclicence_ibfk_1 FOREIGN KEY (content_id) REFERENCES content (content_id) ON DELETE CASCADE
);
