# Plan: every file searchable, by people and by the AI

Status: direction from the owner (2026-12-13), not built. The base chief plans a shared search part for the whole family; Files plugs into it and builds nothing of its own until that part's shape is known (C-14).

## What Files will offer

- **What is found:** every file and folder of the own places (My files, Shared) and of every machine a person can open: name, path, kind, size, date; later the text of documents (txt, md, pdf, docx, xlsx) where the size allows.
- **Who finds what:** a person finds only what they could open themselves (their own places, Shared, their machines). The AI finds only what the person who asks may open, through the base's tools (AI-01, the TOOL rules), never through a door of its own.
- **How machines get into it:** a worker reads the folders of a machine only over a remembered logon (JulOS vault or Files' sealed store); a machine that needs a typed password is not indexed. It walks slowly, at low priority, with the same path rules as the explorer (decision 6), and keeps names, not copies of the files.
- **Today:** `GET /api/files/search` searches the open folder and below it, live (decision 46). It stays as the fallback.

## The base's shape (base chief, 2026-12-13; base `docs/PLAN-SEARCH.md`, sections 2.1, 2.5, B2, B4, 5)

- Files feeds a base table `search_entries` in its own database: `ISearchIndex.UpsertAsync(scope, kind, id, title, fields, text?)`, `RemoveAsync`, and walks as runs (`BeginRun(scope)`/`EndRun`; entries not seen in a finished run are swept, a broken run removes nothing).
- An entry carries an access scope (`person:<id>`, `place:<id>`, `share:<id>`), not a person; at search time Files answers `ISearchAccess.ScopesAsync(caller)` with the places that person may open now, so a machine taken away is hidden at once.
- The AI searches through the base's generated `search`/`query` tools (AI-01); the walk worker is base's B4 (budgeted, nightly and "walk again").
- Files' steps: F1 the names of My files and Shared; F2 machines with a remembered logon; F3 contents.

## Open (the owner's choices, asked by the base chief)

- Which machines are walked, the caps for contents, how often.
