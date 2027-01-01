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
- [x] A window that closes without anything said or typed in it leaves no file.
- [x] A window that closes on an empty page leaves no `.md`. The `.raw.md` and the `.wav` stay.
- [x] A `.md` that another program has put something into is never deleted, also not when this window still
      holds an empty page.
- [x] A start that crashes or is killed leaves at most what it leaves today.
- [x] `docs/guide.md` says it under "The files".

## Decisions
- The file is still created at the start. Its path is what people hand to an agent.

## Out of scope
- The empty files that are there already: `260-tidy-up`.

## Log
- An update ends the process without `Shutdown`, so every one on an empty page left a file as well. It is discarded
  before the restart, and written again when the restart does not happen.
- The name of a dictation was free as soon as its `.md` was gone. In the hour that comes twice in autumn a new window
  would have recorded over the old `.wav`. `Create` looks at all three files now.
- For 250 and 260: a dictation no longer always has a `.md`. Any of the three files can be the only one: the `.wav`
  of a take without text, and the `.md` of a page that was only typed or pasted. An empty `.md` with nothing
  beside it, from a window closed without a word before this, is a case of its own.
- Text that could not be written keeps its empty file. The page decides first, then the disk.
- Empty means 0 bytes. A page with nothing but a line break on it keeps its file.
