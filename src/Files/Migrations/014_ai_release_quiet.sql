-- "Without asking" of a release of a machine or the NAS (decision 105): off unless the person switches it on in the browser. While it is off, the AI's make, rename, copy and move there is refused and its asked twin is used.
alter table files_ai_releases add column no_ask boolean not null default false;
