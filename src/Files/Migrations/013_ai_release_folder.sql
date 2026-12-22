-- A release in an own place belongs to the folder it was given for (decision 104): folder_id names that folder on disk (inode and time of making). When another folder stands at the path, the release counts for nothing. Null for a whole place, a
-- machine, the NAS and Google Drive, where this cannot be known. Releases made before this column name no folder; in My files and Shared the person releases such a folder again.
alter table files_ai_releases add column folder_id text;
