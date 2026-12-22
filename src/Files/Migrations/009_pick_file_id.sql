-- A ticket for a file of Google Drive also remembers the id the file has there (decision 81): a path is made of names, and another file may stand behind the same path later. Null for every other place.
alter table files_pick_tickets add column file_id text;
