-- The address a person typed for a machine of JulOS whose name Files cannot find on the network (decision 137): it then stands in address and port and wins over the name JulOS lists. An own machine's address is always the typed one, so the mark stays false there.
alter table files_connections add column address_typed boolean not null default false;
