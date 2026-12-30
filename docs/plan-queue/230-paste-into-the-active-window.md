---
id: 230-paste-into-the-active-window
track: main
---

# Paste into whatever window was in front

## Intent
With the pin, mumblr floats over the desktop while the work happens elsewhere. "To herdr" serves one
program. The general form is one button that puts the text where the user last was: the window that was in
front before mumblr was clicked. If that one is herdr, it goes the way it goes now, through the CLI.

## Acceptance
- [ ] Settled with Michael first: whether the button names its target, and whether it replaces "To herdr".
- [ ] The target is the last window in front that was not mumblr, and it is still there.
- [ ] The text goes over as a paste, the clipboard is afterwards what it was before, and nothing presses
      Enter.
- [ ] A window mumblr may not send keys to (one that runs as administrator) is said, not ignored.
- [ ] README no longer lists faked keystrokes as something mumblr does not do.

## Decisions
- Michael brought it up in December 2026 and put the herdr button first.

## Out of scope
- Choosing a window from a list.
