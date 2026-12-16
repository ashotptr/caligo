SET search_path TO streamingservice;

ALTER TABLE songplays ADD COLUMN source varchar(20);

UPDATE songplays SET source = 'Last.fm' WHERE plays IS NOT NULL;
