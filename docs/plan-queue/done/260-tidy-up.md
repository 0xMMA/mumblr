---
id: 260-tidy-up
track: main
---

# Clear out old recordings by hand

## Intent
Nothing mumblr writes ever goes away. That is right as a default, and ten minutes of audio are 19 MB. In
the list of recordings there should be a way to get rid of one, of everything older than a week, or of everything.

## Acceptance
- [x] In the recordings window: delete one, delete all older than a week, delete all. Before the last two it says
      how many there are and how much space they take.
- [x] Everything goes to the recycle bin, not away for good.
- [x] A recording whose text is missing, and is not marked as done, is left out of "older than a week", and "all" names it first.
- [x] Only files mumblr has written are touched: `dictated-<timestamp>`, also with the `-1` of a second one in the same
      second, with its own endings and the note of `250-recordings-window` about what is missing. In a repository the
      folder belongs to somebody else.
- [x] Nothing of a window that is still open, this one or another.
- [x] The empty `.md` files from before `240-no-empty-files` go along with what they belong to. Most belong to
      nothing, because nothing was said in their window; those are offered as well.

## Decisions
- By hand first. Once it is clear what people delete, `270-tidy-up-by-itself` does it for them.
- Older than a week is what has not been used for a week. A window can be open for longer than that, and its name only says
  when it was opened.
- A page that was only typed stays. It is in no list, so nobody would know that it goes.
- "Everything" has no second question. It is the other choice, the count is beside it, and it can be taken out of the
  recycle bin again.

## Log
- The recycle bin is not a place every file can go to. On a network drive or when the bin is switched off, Windows
  deletes for good, and every simple way to ask for the bin hides that. The one that is used stops instead.
- It does not when the file is too large for the bin. That one is announced as going there, and was gone in the first
  measurement on Windows. What there is room for is looked up beforehand now.
- A recording goes as a whole or stays as a whole. A player that holds the `.wav` would otherwise have left a recording
  that is listed as without text. The shell goes on with the next file when one fails, so it has to be stopped there too.
- "Only typed" is not the same as "without audio". One slip onto Record gives a typed page a take without a word, and then
  the audio goes and the page stays.
- After **Delete** nothing is selected: the next one moves up under the pointer, and a double click would take it too.
- For 270: `StoredDictation.In` and `PutAway` have all the rules and know nothing of the window.
- The button says **Clean up**. It was "Tidy up" in the first beta, which sounded like a child's room.
