-- The recycle bin of the app's own places (decision 35). Deleting in My files or Shared moves the item to BASE_DATA/trash/<place>/<id>/<name> (a rename on the same file system) and writes a row here; the row is the only way to find the bytes again.
-- user_id is the person who deleted: in "mine" it is the owner (only they see the item), in "shared" everybody who may write Shared sees all items. path is the explorer's original absolute path, name the item's own name, size the bytes (a folder: the sum of its files).
-- Items older than 30 days are removed by a worker. place_id and path are the explorer's, no foreign key on purpose (the place is not a row). No foreign key to users on purpose: when a person is removed their rows and bytes stay until the 30 days are over and the sweep removes both (it goes by the date, and also finds bytes that no row knows).
create table files_trash (
  id         uuid primary key,
  user_id    uuid not null,
  place_id   text not null,
  path       text not null,
  name       text not null,
  is_dir     boolean not null,
  size       bigint not null default 0,
  deleted_at timestamptz not null
);
create index files_trash_by_place on files_trash (place_id, user_id, deleted_at desc);
create index files_trash_by_age on files_trash (deleted_at);
