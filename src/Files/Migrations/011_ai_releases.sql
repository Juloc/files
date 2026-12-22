-- What a person has released for the AI (decision 93): a whole place (path "/") or a folder with everything below it. Nothing is released until the person does it. path is the explorer's cleaned absolute path. account is only for Google Drive: the
-- address of the connected Google account the release was made for, so a release never carries over to another account. Releases go with their person.
create table files_ai_releases (
  user_id    uuid not null references users(id) on delete cascade,
  place_id   text not null,
  path       text not null,
  account    text,
  created_at timestamptz not null,
  primary key (user_id, place_id, path)
);
create index files_ai_releases_by_place on files_ai_releases (place_id);
