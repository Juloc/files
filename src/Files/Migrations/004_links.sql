-- Share links for ONE file of the app's own places, for a person who has no account (decision 32). The token is shown once and only its SHA-256 is stored (FILE-04): no row, history line or log holds it.
-- A link belongs to the person who made it (user_id); it dies with them, when they can no longer read the file, when the app removes or replaces the path (the explorer deletes the rows then, also below a folder, for every maker), and when the file is not the one it was:
-- size and modified_at are the file's at creation, and the public door refuses a link whose file differs (an edit, or any change outside the app). place_id and path are the explorer's, no foreign key on purpose (the file is not a row).
-- downloads counts the requests of the bytes. Links that ran out more than a week ago are removed when the same person makes a new one.
create table files_links (
  id          uuid primary key,
  user_id     uuid not null references users (id) on delete cascade,
  place_id    text not null,
  path        text not null,
  token_hash  bytea not null unique,
  created_at  timestamptz not null,
  expires_at  timestamptz not null,
  downloads   integer not null default 0,
  size        bigint not null,
  modified_at timestamptz not null
);
create index files_links_by_file on files_links (user_id, place_id, path);
