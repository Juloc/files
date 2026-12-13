-- The remembered password of an own machine, for a person who has no JulOS (decision 69). It is sealed with the base's SecretBox (AES-256-GCM, the key is a file in the data folder, not in this database)
-- and bound to the id of this row, so a copy of the column opens nothing and a value moved to another row does not decrypt. Null: nothing is remembered. A machine of the JulOS hosts keeps its password in the
-- JulOS vault instead and never here (decision 64): a row has the one or the other, never both.
alter table files_connections add column secret_sealed bytea;
