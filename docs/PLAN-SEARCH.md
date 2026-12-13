# Plan: every file searchable, by people and by the AI

Status: direction from the owner (2026-12-13), not built. The base chief plans a shared search part for the whole family; Files plugs into it and builds nothing of its own until that part's shape is known (C-14).

## What Files will offer

- **What is found:** every file and folder of the own places (My files, Shared) and of every machine a person can open: name, path, kind, size, date; later the text of documents (txt, md, pdf, docx, xlsx) where the size allows.
- **Who finds what:** a person finds only what they could open themselves (their own places, Shared, their machines). The AI finds only what the person who asks may open, through the base's tools (AI-01, the TOOL rules), never through a door of its own.
- **How machines get into it:** a worker reads the folders of a machine only over a remembered logon (JulOS vault or Files' sealed store); a machine that needs a typed password is not indexed. It walks slowly, at low priority, with the same path rules as the explorer (decision 6), and keeps names, not copies of the files.
- **Today:** `GET /api/files/search` searches the open folder and below it, live (decision 46). It stays as the fallback.

## Open until the base's part is known

- Where the index lives (the base's store or Files' database), how it is kept fresh (walk on a timer or change events), and the size limit for the text of documents.
