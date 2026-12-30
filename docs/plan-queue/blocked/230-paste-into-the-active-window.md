---
id: 230-paste-into-the-active-window
track: main
---

# Paste into whatever window was in front

## Intent
With the pin, mumblr floats over the desktop while the work happens elsewhere. "To herdr" serves one
program. The general form is one button that puts the text where the user last was: the window that was in
front before mumblr was clicked. If that one is herdr, it goes the way it goes now, through the CLI.

It is also what somebody without herdr is missing: one terminal with Claude Code in it, and no button that
leads there, only Copy.

## Acceptance
- [ ] Settled with Michael first: whether the button names its target, and whether it replaces "To herdr".
- [ ] The target is the last window in front that was not mumblr, and it is still there.
- [ ] The text goes over as a paste, the clipboard is afterwards what it was before, and nothing presses
      Enter.
- [ ] A window mumblr may not send keys to (one that runs as administrator) is said, not ignored.
- [ ] README no longer lists faked keystrokes as something mumblr does not do.

## Decisions
- Michael brought it up in December 2026 and put the herdr button first.
- 2026-12-30: herdr is enough for him for now. Looked into, not to be built until he asks.
- 2026-12-30: he sees it as a larger feature of its own, for the people who do not use herdr, and wants it at
  the back of the list.

## What others do, and what Windows allows (2026-12-30)
- The usual way is the clipboard and a simulated paste. Handy has it as a setting per user: Ctrl+V in general,
  Shift+Insert for Windows Terminal, cmd and PowerShell, because they treat Ctrl+V differently
  (https://handy.computer/docs/paste-methods). A target that is a terminal therefore needs its own key.
- Where the paste fails, the text stays on the clipboard and the user is told so. Wispr Flow shows a card with
  the text and a Copy button (https://docs.wisprflow.ai/articles/7971211038-fix-text-not-pasting-after-dictation).
- A window that runs as administrator does not take input from one that does not, and `SendInput` does not say
  so: neither its return value nor `GetLastError` names the reason
  (https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-sendinput). It has to be asked
  beforehand, from the process the window belongs to. For such a window Wispr Flow has its users start it as
  administrator too, which mumblr should not: Claude runs underneath it.
- The text need not end up in the clipboard history: `ExcludeClipboardContentFromMonitorProcessing`
  (https://learn.microsoft.com/en-us/windows/win32/dataxchg/clipboard-formats).
- What mumblr has already: bringing a window to the front, not doing so for somebody who has moved on, and
  clearing the page with an undo. What herdr gives for free and this does not: knowing that the text has
  arrived, and that nobody is being asked a question it would answer. So the page should not be cleared here.

## Out of scope
- Choosing a window from a list.
