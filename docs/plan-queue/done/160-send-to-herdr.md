---
id: 160-send-to-herdr
track: main
---

# Put the dictation into the herdr pane the user is looking at

## Intent
The dictation usually ends up as a prompt for a coding agent, and today that is Copy, switch window,
paste. When herdr (a terminal multiplexer for coding agents) is installed, one button puts the text into
the pane the user is looking at - on whichever connected machine - and stops there. The user reads it
and presses Enter. mumblr never submits a prompt: the moment it does, the user stops trusting the
button, and the button exists only to save the copy-paste.

## Acceptance
- [x] The button appears only when herdr is installed. Its absence costs no width and no error.
- [x] The text goes into the focused pane of the machine that is selected in herdr, local or over SSH.
- [x] An agent that shows a question (`blocked`) is refused with a message that says why.
- [x] The text goes through `herdr pane send-text`, never `pane run` or `agent prompt` (both send
      Enter), wrapped as a paste, with every control character stripped before wrapping.
- [x] Whatever is already in the input stays; the dictation is appended, like a paste.
- [x] Pressed during a recording it stops the take, waits for the last words and sends then.
- [x] The footer says where it went.
- [x] Unit tests over a fake herdr, and a live test against a session of its own that checks the bytes.
- [ ] By hand on Windows: into Claude Code in a herdr pane, local and on a machine over SSH; several
      lines, unsent.
- [x] README and `RELEASE_NOTES.md` describe the button.

## Decisions
- Michael: the cheap version first - one button, no confirmation, into the active pane, provided herdr is
  installed. Together with a pin that keeps the window in front, so it can float over the terminal.
- Every server has a focused pane; what the user sees is the one on the selected machine.
  `herdr machine list --json` says which that is (`selected`, written whenever another one is
  picked). The documentation does not mention it, so a version without the field gets a message instead of
  a guess.
- An agent that is `working` is a target: telling it the next thing while it works is what the user does.
- A pane without an agent gets one line. An agent on a server reached by plain `ssh` is one of those, so
  refusing would hit exactly the setup this is for; and without a line break no shell runs anything.
- The text is an argument, and Windows caps a command line at 32767 characters: it goes in pieces inside
  one pair of paste markers. A paste that breaks off is closed.
- The same text as Copy takes, note included.
- The herdr skill tells agents not to control a session from outside herdr. mumblr is not an agent
  improvising - it acts on an explicit click.

## Out of scope
- Submitting, `agent prompt`, or pressing any key in the pane.
- Choosing another pane than the focused one, starting agents or panes.
- Other applications: 230.

## Log
- After the first use: with the text over there, the next key still went to mumblr. The window herdr runs
  in now comes to the front. Michael had also thought of sending Enter along, as an opt-in on holding the
  button; with the focus over there it is one key anyway, so that waits until it is missed.
- A page that stayed full after sending went along with the next message, several times on the first day.
  It is cleared now, unless something was added while the text was on its way.
- In use on Windows since beta.2, into Claude Code on a machine over SSH, several lines, unsent. Not tried:
  a pane on the Windows computer itself, and which window comes up with several terminals open.
- The open question of the first version - a CLI on the client does not reach a herdr on a server - was
  answered by herdr itself: with the servers saved as machines, `--machine <id>` does.
- The confirmation that named the pane is gone. It guarded against the wrong pane; the footer now says
  which it was, and nothing has been submitted by then.
- With four things in the first row the level trace had no room left at 400 px. It moved into the second
  row, in place of the settings, which cannot be changed during a take anyway - and is longer there than
  it was.
- Measured on Linux with herdr 0.9.5: umlauts, emoji, quotes and 20000 characters arrive as sent. A call
  over SSH on Windows opens a connection every time, so three calls can take a few seconds there; not
  measured.
