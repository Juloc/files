-- The folders a person pinned in the tree of the explorer. One row per person, place and path; the person is named in every statement (DATA-03), the rows go with the person.
-- place_id is "mine", "shared" or the id of a machine's place (no foreign key: places are not rows of this database); the path is the absolute path of the folder in that place.
create table files_pins (
  user_id   uuid not null references users (id) on delete cascade,
  place_id  text not null,
  path      text not null,
  added_at  timestamptz not null default now(),
  primary key (user_id, place_id, path)
);
