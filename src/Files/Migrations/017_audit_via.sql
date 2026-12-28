-- The history says when a step came through the drive, and from which computer (the name of its key); null for the browser and everything else.
alter table files_audit add column via text;
