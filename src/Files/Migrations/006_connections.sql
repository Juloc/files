-- The machine connections of a person (decision 64, docs/PLAN-MACHINES.md): where to log on (address, port, login) and how (password or key). The metadata only: the password or the private key is NEVER here, it lives in the JulOS vault under
-- the key files.conn.<id>, so a copy of this table opens no machine. A connection belongs to the person who made it (user_id) and dies with them.
-- host_id is the machine of the JulOS list when it was picked from there (no foreign key: JulOS is another system), null for an address typed by hand (a NAS).
-- host_key_algorithm and host_key_fingerprint are the key of the machine the person confirmed (decision 7: a new or a changed key is shown and asked for); both or neither.
create table files_connections (
  id                    uuid primary key,
  user_id               uuid not null references users (id) on delete cascade,
  name                  text not null,
  host_id               uuid,
  address               text not null,
  port                  integer not null check (port between 1 and 65535),
  login                 text not null,
  auth_kind             text not null check (auth_kind in ('password', 'key')),
  host_key_algorithm    text,
  host_key_fingerprint  text,
  created_at            timestamptz not null,
  changed_at            timestamptz not null,
  check ((host_key_algorithm is null) = (host_key_fingerprint is null))
);
create index files_connections_by_person on files_connections (user_id, name, id);
