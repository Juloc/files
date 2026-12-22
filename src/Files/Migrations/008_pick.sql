-- Other apps pick files from Files and save a file into it (decision 74, the contract files.pick / files.save). Two short-lived, single-use rows; the token is 256 random bits and only its SHA-256 is stored (FILE-04), so no row, log or history line holds it.
-- A ticket stands for ONE file the person chose in the embedded pick page: it is bound to the person, to the hub subject of that person (when linked), to the connected app (its id in the connect list and its key as the app calls itself) and to the place, path, size and
-- modified time the file had when it was chosen. The consumer's server redeems it once with its connect key (scope files.pick); the file is read fresh then and a changed size or time is refused. A slot is the same for a file the consumer wants to put INTO Files: the
-- folder and the name were chosen in the embedded save page, max_bytes is the size the consumer announced. Both live ten minutes. place_id, path and folder are the explorer's, no foreign key on purpose (a file is not a row); a removed person takes their rows with them.
-- Rows that ran out are removed by the daily sweep of the existing worker.
create table files_pick_tickets (
  token_hash    bytea primary key,
  user_id       uuid not null references users (id) on delete cascade,
  hub_sub       text,
  app           text not null,
  connection_id uuid not null,
  place_id      text not null,
  path          text not null,
  size          bigint not null,
  modified_at   timestamptz not null,
  created_at    timestamptz not null,
  expires_at    timestamptz not null,
  used_at       timestamptz
);
create index files_pick_tickets_by_person on files_pick_tickets (user_id, expires_at);
create index files_pick_tickets_by_expiry on files_pick_tickets (expires_at);

create table files_save_slots (
  token_hash    bytea primary key,
  user_id       uuid not null references users (id) on delete cascade,
  hub_sub       text,
  app           text not null,
  connection_id uuid not null,
  place_id      text not null,
  folder        text not null,
  name          text not null,
  max_bytes     bigint not null,
  created_at    timestamptz not null,
  expires_at    timestamptz not null,
  used_at       timestamptz
);
create index files_save_slots_by_person on files_save_slots (user_id, expires_at);
create index files_save_slots_by_expiry on files_save_slots (expires_at);
