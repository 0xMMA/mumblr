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
- [x] Opens from the `...` menu, next to **Open folder**, as a window of its own like the settings.
- [x] One row per dictation, newest first: date and time, length, the first words of the `.raw.md`, and whether the
      text is there, missing, or missing in part.
- [x] A row without its text offers **Transcribe again**. The text goes into that dictation's `.raw.md`, and from there
      it can be copied or taken onto the page.
- [x] What is missing survives the window: the stretches that failed are written down beside the recording when
      they fail, and crossed out when they have been fetched.
- [x] Recordings from before this, which have no such note: a `.wav` with audio in it and no `.raw.md` is shown as
      without text, which it may be because nothing was said. One that has been fetched and had no words in it is
      written down as done, and any row can be marked as done by hand, so that nothing is missing forever.
- [x] A recording another mumblr window is still writing is shown as running and cannot be touched.
- [x] A start in a folder with something missing says so once, quietly.
- [x] The audio can be played from the list, or at least opened by any player, also while its window is open: on
      Windows a program that does not share writing is refused as long as mumblr holds the file.
- [x] A few hundred files open without a wait.

## Decisions
- The folder of this window only, as Michael described it on 2027-01-01. No search over the whole disk.
- It is a list for finding and fetching. Reading and editing stay on the page.

## Out of scope
- Deleting: `260-tidy-up`.

## Log
- What is missing is in `dictated-<timestamp>.missing.json`. Also when a window is closed in the middle of a take and its
  text does not come, which nobody was told until now, and as a precaution as long as a take runs: after a crash nobody
  can say how much of it had arrived, so all of it is offered again.
- A take nobody spoke in gets a note as well, or it would be listed as missing. Only recordings from before this
  can be either, and the start does not count those.
- The audio is not let go of between two takes. A player that holds the file when the next take starts would stop the
  recording. **Play** opens a copy of the one that is open here; from the folder a player can still be refused.
- An open window is known to the others by a named mutex (`DictationClaim`). An older mumblr has none; on Windows its
  lock on the `.wav` says the same once it has recorded something.
- An update no longer waits until a loss is dealt with, only for a text that is on its way.
- For 260: a recording is up to four files now, the note included. `Recording.In` leaves out what was only typed and
  takes with less than a tenth of a second, so a tidy-up needs a look of its own at the folder.
