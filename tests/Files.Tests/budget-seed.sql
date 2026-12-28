-- Rows for the page budget test (PageBudgetTests): run once, before the pages are asked, with the id of the test person as $1.
-- Made-up data only (SEC-06). Every list of the app has 10 000 rows here, so a page that asks in a loop or draws everything is red.
with files as (
  -- the history of the file explorer: the page shows the last 200 of a person's lines (the newest 2000 are kept; 10 000 here asks the query to stay on the index)
  insert into files_audit (at, user_id, place_id, place_name, action, path, result, detail, items)
  select now() - make_interval(secs => g), $1, 'host-' || (g % 5), 'Machine ' || (g % 5), (array['upload', 'rename', 'delete', 'copy', 'move', 'mkdir'])[1 + g % 6], '/home/user/folder-' || g || '/file-' || g || '.txt', (array['ok', 'started', 'failed'])[1 + g % 3], null, 1
  from generate_series(1, 10000) g
),
computers as (
  -- the page "Use as a drive": a person has at most a handful of live keys; 10 are all there can be, with long names
  insert into access_tokens (id, user_id, name, hash, read_only, created_at, created_by, expires_at, last_used_at, scope)
  select gen_random_uuid(), $1, 'Computer with a rather long name number ' || g, 'seed-filler-not-a-key-' || g, false, now(), $1, now() + make_interval(days => g * 10), now() - make_interval(hours => g), 'drive'
  from generate_series(1, 10) g
)
select 1 where $1::uuid is not null;
