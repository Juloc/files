-- Each access to a machine or the NAS says whether Files may only read there (decision 139, the owner, 24 Dec: "read and write" unless the person chose "read only"). It replaces the one switch files.write for all machines:
-- where an administrator had switched writing off, the accesses that are there stay read only until their person allows it.
alter table files_connections add column read_only boolean not null default false;
update files_connections set read_only = true where exists (select 1 from instance_settings where key = 'files.write' and value = 'false'::jsonb);
delete from instance_settings where key = 'files.write';
