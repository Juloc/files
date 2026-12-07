-- The history of the file explorer (the table of the old JulOS migration 019_files_audit): every changing step (upload, make folder, rename, delete, copy, move), every read of a file as root and every failure.
-- Who (user_id), which place (place_name: the name of the place of that time; place_id: "shared" or the id of the connection or host, no foreign key on purpose: the history survives the removal of a connection), which action, which path (shortened),
-- the result (started, ok, failed, denied, cancelled), a short code, the number of items, when. Never contents and never passwords: only paths, counts and codes.
create table files_audit (
  id          bigint generated always as identity primary key,
  at          timestamptz not null,
  user_id     uuid not null references users (id) on delete cascade,
  place_id    text not null,
  place_name  text not null,
  action      text not null,
  path        text,
  result      text not null,
  detail      text,
  items       integer
);
create index files_audit_user_idx on files_audit (user_id, id desc);
