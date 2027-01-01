---
id: 240-no-empty-files
track: main
---

# Leave no empty file behind

## Intent
Every start creates `dictated-<timestamp>.md` at once, so that a Claude Code session can be pointed at it
before the first word. Two things leave it at 0 bytes: a window that was closed without a word, and a page that
was cleared, which To herdr does every time. In a folder that is used for weeks, `mumblr` in the documents above
all, most of the files are empty and look broken. Michael found them on 2027-01-01 and took them for a fault.

## Acceptance
- [ ] A window that closes without anything said or typed in it leaves no file.
- [ ] A window that closes on an empty page leaves no `.md`. The `.raw.md` and the `.wav` stay.
- [ ] A `.md` that another program has put something into is never deleted, also not when this window still
      holds an empty page.
- [ ] A start that crashes or is killed leaves at most what it leaves today.
- [ ] `docs/guide.md` says it under "The files".

## Decisions
- The file is still created at the start. Its path is what people hand to an agent.

## Out of scope
- The empty files that are there already: `260-tidy-up`.
