---
id: 250-recordings-window
track: main
---

# See the recordings in this folder, and fetch the text that is missing

## Intent
Since 0.5.1 a take that speech-to-text has let down can be transcribed again, but only as long as its window is
open. Somebody whose credits are used up may wait for the next month instead of buying more. By then the
window is long gone, and what is left is a `.wav` among many with nothing to say that its text is missing.

A list of what is in the folder this window records into: when, how long, how it begins, and whether the text is
there. What is missing stands out and can be fetched from there.

## Acceptance
- [ ] Opens from the `...` menu, next to **Open folder**, as a window of its own like the settings.
- [ ] One row per dictation, newest first: date and time, length, the first words of the `.raw.md`, and whether the
      text is there, missing, or missing in part.
- [ ] A row without its text offers **Transcribe again**. The text goes into that dictation's `.raw.md`, and from there
      it can be copied or taken onto the page.
- [ ] What is missing survives the window: the stretches that failed are written down beside the recording when
      they fail, and crossed out when they have been fetched.
- [ ] Recordings from before this, which have no such note: a `.wav` with audio in it and no `.raw.md` is shown as
      without text, which it may be because nothing was said. One that has been fetched and had no words in it is
      written down as done, and any row can be marked as done by hand, so that nothing is missing forever.
- [ ] A recording another mumblr window is still writing is shown as running and cannot be touched.
- [ ] A start in a folder with something missing says so once, quietly.
- [ ] The audio can be played from the list, or at least opened by any player, also while its window is open: on
      Windows a program that does not share writing is refused as long as mumblr holds the file.
- [ ] A few hundred files open without a wait.

## Decisions
- The folder of this window only, as Michael described it on 2027-01-01. No search over the whole disk.
- It is a list for finding and fetching. Reading and editing stay on the page.

## Out of scope
- Deleting: `260-tidy-up`.
