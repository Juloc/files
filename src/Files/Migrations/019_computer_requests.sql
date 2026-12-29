-- Connecting a computer with one tap (docs/DRIVE.md): a computer asks, a signed-in person allows on their phone, the computer fetches its key once. Only hashes of what the computer holds (device) and of what stands in the link (code) are here, never a key:
-- the key is made in the moment it is fetched. The number is shown on both screens to compare and is no secret. A row is deleted when it is an hour old, at the next request or by the daily sweep.
create table files_computer_requests (
  id          uuid primary key,
  device_hash text not null unique check (device_hash ~ '^[0-9a-f]{64}$'),
  code_hash   text not null unique check (code_hash ~ '^[0-9a-f]{64}$'),
  number      text not null check (number ~ '^[0-9]{4}$'),
  name        text not null check (char_length(name) between 1 and 40),
  -- where the request came from: the key requests are counted by (an IPv6 counts as its /64), and the address the card shows, null when it is not known to be the computer's own
  client      text not null,
  address     text,
  state       text not null default 'waiting' check (state in ('waiting', 'allowed', 'denied', 'used')),
  -- who allowed it, and in which session: when that session has ended, there is no key
  user_id     uuid references users (id) on delete cascade,
  session_id  uuid,
  -- the person chose that this computer takes the place of the one of the same name: the old key ends in the moment the new one is made
  replaces    boolean not null default false,
  created_at  timestamptz not null,
  ends_at     timestamptz not null,
  asked_at    timestamptz,
  check (state not in ('allowed', 'used') or (user_id is not null and session_id is not null))
);
create index files_computer_requests_created on files_computer_requests (created_at);
create index files_computer_requests_user on files_computer_requests (user_id) where user_id is not null;
