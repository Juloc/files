-- The files a person opened lately, for the start page of the explorer ("Zuletzt"). One row per person, place and path; the time is the last opening. The person is named in every statement (DATA-03), the rows go with the person.
-- Kept apart from the history (files_audit): a read of a local file is no line there, and reads must never push the lines of changes out of its 2000 per person.
create table files_recent (
  user_id    uuid not null references users (id) on delete cascade,
  place_id   text not null,
  path       text not null,
  opened_at  timestamptz not null default now(),
  primary key (user_id, place_id, path)
);
create index files_recent_by_time on files_recent (user_id, opened_at desc);
