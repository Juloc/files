-- "Send to" (docs/DRIVE.md): the name of the folder in My files that sent files land in. It is chosen once, in the person's language, and stays.
create table files_drive_inbox (
  user_id uuid primary key references users (id) on delete cascade,
  name    text not null
);
