-- What an AI's change of files can be taken back with (decision 92): one row per undoable tool call, read by undo_file_change and undo_settings from its id alone, gone once used. data holds paths, sizes, times, a short hash of a content and the id
-- of a kept text in the recycle bin, never a content. user_id is the person the AI acted for. No foreign key to users on purpose (as files_trash): the newest 500 of a person are kept.
create table files_ai_undo (
  id         uuid primary key,
  user_id    uuid not null,
  kind       text not null,
  data       jsonb not null,
  created_at timestamptz not null
);
create index files_ai_undo_by_person on files_ai_undo (user_id, created_at desc);
