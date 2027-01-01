---
id: 260-tidy-up
track: main
---

# Clear out old recordings by hand

## Intent
Nothing mumblr writes ever goes away. That is right as a default, and ten minutes of audio are 19 MB. In
the list of recordings there should be a way to get rid of one, of everything older than a week, or of everything.

## Acceptance
- [ ] In the recordings window: delete one, delete all older than a week, delete all. Before the last two it says
      how many there are and how much space they take.
- [ ] Everything goes to the recycle bin, not away for good.
- [ ] A recording whose text is missing, and is not marked as done, is left out of "older than a week", and "all" names it first.
- [ ] Only files mumblr has written are touched: `dictated-<timestamp>`, also with the `-1` of a second one in the same
      second, with its own endings and the note of `250-recordings-window` about what is missing. In a repository the
      folder belongs to somebody else.
- [ ] Nothing of a window that is still open, this one or another.
- [ ] The empty `.md` files from before `240-no-empty-files` go along with what they belong to. Most belong to
      nothing, because nothing was said in their window; those are offered as well.

## Decisions
- By hand first. Once it is clear what people delete, `270-tidy-up-by-itself` does it for them.
