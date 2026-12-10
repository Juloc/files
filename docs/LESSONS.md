# Lessons

What went wrong in this app, so it happens once (DOC-06). Three lines each: what happened, why, what prevents it now. Read this and `base/LESSONS.md` before work. Nothing private (SEC-06).

- **Every signed-in page was empty on a wide screen** (2026-12-10, base 2.0.0-dev.54). The base's top bar body got `flex-basis: 0`, so the wrapped row kept it beside the bar with no width; the sync was pushed without a walkthrough (the state said "the walkthrough has not run"). *Prevents it now:* no sync of the base and no deploy without a green `base/tools/check.sh` including the walkthrough; a stopgap in `app.css` until the base fixes it.
