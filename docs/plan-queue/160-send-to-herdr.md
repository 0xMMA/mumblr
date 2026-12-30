---
id: 160-send-to-herdr
track: main
---

# Send the dictation into a herdr agent pane, never submitted

## Intent
The dictation usually ends up as a prompt for a coding agent, and today that is Copy, switch
window, paste. When herdr (a terminal multiplexer for coding agents) is installed, a **Send to
herdr** button puts the whole dictation into the input of the agent pane the user is looking at -
after a confirmation that names that pane - and stops there. The user reads it, edits it, and
presses Enter themselves. mumblr never submits a prompt: the moment it does, the user stops
trusting the button, and the button exists only to save the copy-paste.

## Acceptance
- [ ] The button appears only when a `herdr` executable is found on `PATH`. Its absence costs no
      toolbar width and no error.
- [ ] Clicking it resolves the focused pane through the herdr CLI (`pane list`, `tab list`,
      `workspace list`; JSON) and asks for confirmation naming workspace label, tab, the
      recognized agent and its state. Cancel sends nothing.
- [ ] Only a pane with a recognized agent in `idle` or `done` is a target. A bare shell, an agent
      that is `working`, or one showing an approval/question (`blocked`) is refused with a status
      message that says why - a bare shell would execute every line, and a dialog would take the
      text as its answer.
- [ ] Send targets the pane ID shown in the dialog, not whatever is focused at the moment of the
      click, and re-checks its state right before writing.
- [ ] The text goes through `herdr pane send-text`, never `pane run` or `agent prompt` (both send
      Enter). mumblr wraps it in bracketed-paste markers itself, normalizes line endings to `\n`,
      and strips every other control character - including ESC, so the dictation cannot close
      the paste early - before wrapping.
- [ ] Whatever is already in the agent's input stays; the dictation is appended, like a paste.
- [ ] After sending, the status line says where it went and that Enter is the user's
      ("Sent to mumblr › tab 1 › claude - review it there and press Enter.").
- [ ] Unit tests over a fake herdr runner: sanitizing (CR, CRLF, ESC, the end marker, other C0
      characters), target refusal per state, the dialog's pane ID being the one written to,
      cancel writes nothing, button hidden without herdr.
- [ ] A live test (gated, and skipped without herdr) splits a probe pane, runs a byte dump there,
      sends a dictation full of CR/ESC through the real CLI, asserts the bytes that arrive, and
      closes the pane it created.
- [ ] Windows by-hand check: herdr for Windows is a beta. Send into Claude Code in a herdr pane
      on Windows; the text sits in the input, multi-line, unsent.
- [ ] Every new string is English; README and `RELEASE_NOTES.md` describe the button.

## Open before this can start
The second decision below no longer holds: herdr may run on a remote server over SSH, while mumblr
runs on the Windows client. A CLI on the client does not reach it.
What works there has to be client side - the text pasted into whatever terminal has the focus - which
the README rules out today ("No cursor injection into other applications"). Settle that first; this
task may turn into a different one.

## Decisions
- Measured on Linux with herdr 0.9.3 against Claude Code: `pane send-text` writes the bytes
  exactly as given, with no Enter and **no** bracketed-paste wrapping even when the app has it
  enabled. A `\r` in the text is an Enter. Wrapped text arrived intact and Claude Code kept it in
  the input; so did unwrapped `\n` lines - but a shell executes those, hence the wrapping and the
  agent-only target rule both.
- herdr runs on the same Windows machine as mumblr (Michael). No `--machine` / SSH target in v1.
- The whole dictation, as Copy takes it. No selection mode.
- Append, never clear the agent's input first - clearing would delete text the user has not seen.
- The text is an argument to `herdr pane send-text`. Windows caps a command line at 32767
  characters; above a safe margin, send in several `send-text` calls inside one pair of paste
  markers rather than refusing a long dictation.
- The herdr skill tells agents not to control a session from outside herdr. mumblr is not an
  agent improvising - it acts on an explicit click with a confirmation - so it uses the default
  session from outside, as the CLI allows.

## Out of scope
- Submitting, `agent prompt`, or pressing any key in the pane.
- Choosing a pane other than the focused one, remote machines, starting agents or panes.
- Sending command results or the command log.
