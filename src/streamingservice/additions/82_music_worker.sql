SET search_path TO streamingservice;

CREATE TABLE musicworker (
  worker_id smallint NOT NULL DEFAULT 1,
  paused boolean NOT NULL DEFAULT false,
  run_now_left integer NOT NULL DEFAULT 0,
  run_now_until timestamp DEFAULT NULL,
  window_started_at timestamp DEFAULT NULL,
  window_used integer NOT NULL DEFAULT 0,
  last_scan_at timestamp DEFAULT NULL,
  last_scan jsonb,
  updated_at timestamp NOT NULL,
  PRIMARY KEY (worker_id),
  CONSTRAINT musicworker_one_row CHECK (worker_id = 1)
);

INSERT INTO musicworker (worker_id, paused, run_now_left, window_used, updated_at)
VALUES (1, false, 0, 0, LOCALTIMESTAMP);
