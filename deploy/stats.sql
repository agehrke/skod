-- Usage stats on demand (the app also logs a "Stats:" line at startup and daily):
--   sudo sqlite3 -readonly /var/lib/skod/skod.db < <app dir>/stats.sql   (deploy copies this file into the app dir)
-- Timestamps are ISO-8601 UTC text, so string comparison is chronological.
.mode box

SELECT COUNT(*)                                                                       AS users,
       COUNT(protected_session)                                                       AS signed_in,
       COUNT(protected_password)                                                      AS keep_signed_in,
       SUM(COALESCE(last_seen_at, last_login_at) >= strftime('%Y-%m-%dT%H:%M:%S', 'now', '-1 day'))   AS active_24h,
       SUM(COALESCE(last_seen_at, last_login_at) >= strftime('%Y-%m-%dT%H:%M:%S', 'now', '-7 days'))  AS active_7d,
       SUM(COALESCE(last_seen_at, last_login_at) >= strftime('%Y-%m-%dT%H:%M:%S', 'now', '-30 days')) AS active_30d
FROM users;

-- Events per week, newest first (login, relogin, book, waitlist, book-failed, cancel, cancel-failed, sign-out).
SELECT strftime('%Y-W%W', at) AS week, kind, COUNT(*) AS n
FROM events
GROUP BY week, kind
ORDER BY week DESC, kind
LIMIT 40;

-- Most favourited classes and instructors.
SELECT CASE kind WHEN 0 THEN 'class' ELSE 'instructor' END AS kind, name, COUNT(*) AS users
FROM favorites
GROUP BY kind, ref_id
ORDER BY users DESC, name
LIMIT 15;
