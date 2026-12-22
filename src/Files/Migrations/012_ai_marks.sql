-- How what an AI's copy or move made looked when its job ended (decision 98): the undo takes back only what still looks like that. path is where the entry arrived, mark its short fingerprint (never a name or a content of what lies below). A row goes
-- once its undo row is gone.
create table files_ai_marks (
  job_id     uuid not null,
  user_id    uuid not null,
  path       text not null,
  mark       text not null,
  created_at timestamptz not null,
  primary key (job_id, path)
);
create index files_ai_marks_by_person on files_ai_marks (user_id, created_at);
