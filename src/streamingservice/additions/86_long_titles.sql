SET search_path TO streamingservice;

DROP VIEW popularcontent;
DROP VIEW engagingcontent;

ALTER TABLE content ALTER COLUMN title TYPE varchar(500);
ALTER TABLE album ALTER COLUMN title TYPE varchar(500);
ALTER TABLE single ALTER COLUMN title TYPE varchar(500);
ALTER TABLE musicremoval ALTER COLUMN title TYPE varchar(500);
ALTER TABLE musicrequest ALTER COLUMN title TYPE varchar(500);

CREATE VIEW popularcontent AS
WITH popularcontent AS (
    SELECT
        c.content_id,
        COUNT(w.user_id) AS totalviews
    FROM
        content c
    LEFT JOIN watchhistory w ON c.content_id = w.content_id
    GROUP BY c.content_id
    ORDER BY totalviews DESC
    LIMIT 10
)
SELECT c.content_id, c.title, pc.totalviews
FROM content c
JOIN popularcontent pc ON c.content_id = pc.content_id;

CREATE VIEW engagingcontent AS
WITH
    contentviews AS (
        SELECT content_id, COUNT(*) AS total_views
        FROM watchhistory
        GROUP BY content_id
    ),
    contentinteractions AS (
        SELECT content_id, COUNT(DISTINCT user_id) AS total_interactions
        FROM usercontentinteraction
        GROUP BY content_id
    ),
    contentcomments AS (
        SELECT content_id, COUNT(*) AS comments_left
        FROM comment
        GROUP BY content_id
    )
SELECT
    c.content_id,
    c.title,
    COALESCE(cv.total_views, 0) AS total_views,
    COALESCE(ci.total_interactions, 0) AS total_interactions,
    COALESCE(cc.comments_left, 0) AS comments_left,
    ROUND((ci.total_interactions + cc.comments_left)::numeric / cv.total_views, 4) AS engagement_ratio
FROM
    content c
LEFT JOIN contentviews cv ON c.content_id = cv.content_id
LEFT JOIN contentinteractions ci ON c.content_id = ci.content_id
LEFT JOIN contentcomments cc ON c.content_id = cc.content_id
WHERE
    COALESCE(cv.total_views, 0) > 0
ORDER BY
    engagement_ratio DESC NULLS LAST
LIMIT 10;
