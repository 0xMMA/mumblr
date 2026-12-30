---
id: 200-one-column-window
track: main
---

# One narrow window, one field for commands, and less of everything

## Intent
The window had grown a button per idea: prompts, config, reload, refresh, a badge, a status bar. The
Grammar and Prompt buttons went unused; what actually happened was Copy, paste, and a line typed in
front saying that the text is speech-to-text. The window should stand beside a terminal like a
sidebar, be understood at a glance, and do that loop without the typing.

## Acceptance
- [x] One field takes a command, typed or spoken. `/` lists the shipped `/grammar` and `/prompt`,
      then the user's own skills and commands, then those of enabled plugins.
- [x] Copy puts the speech-to-text line in front, on from the start, with a visible switch at Copy.
- [x] An edit is announced briefly with an undo that expires; the history is there when asked for.
- [x] The layout holds from 400 px to a maximized window and opens where it was closed.
- [x] The prompt files, their folder, their button and their migration are gone.
- [x] README, `RELEASE_NOTES.md` and `AGENTS.md` describe the window as it is.

## Decisions
- Michael: the note is on by default, with the switch at Copy rather than in a menu.
- Michael: narrow by default, "almost like a sidebar hacked in", readable when maximized.
- Michael: Grammar and Prompt go into the `/` menu.
- Michael: after an edit something small that leaves by itself; the history is opt-in.
- Skills are read as text and only from the user's own `.claude`. `--safe-mode` stays, because the
  hooks it switches off would touch the dictation.
- A failed or cancelled command goes back into the field instead of getting a retry button.

## Out of scope
- Getting the text into a terminal on another machine (160).

## Log
- Prompts as files lasted one minor version. Everything they did, Claude Code's own command folder
  does, and there the same file works in both places.
- Abort (#3) was deferred in the roadmap and came in anyway: with the old window a wrong command cost
  a wait, with one field at the bottom it locked the only thing there is. The undo snapshot is now
  taken after the edit and only for a change, so no failure path has to throw one away.
- Undo restores the text around what was dictated since, not the whole snapshot. Before, a take made
  after the edit was lost with it.
- A design review by a fresh pair of eyes found what the tests could not: a spoken command was blue
  though the user was speaking, the line spacing multiplied the font's own, and the undo ran out
  while the window was in the background.
- The code review found bugs older than this window that would have cost text: a hang when closing
  during a take, a lock when the file could not be written, defaults written over a settings file with a
  typo. They are fixed here, because the new Cancel promised a way out of states it could not leave.
- A command now exists from the moment it is asked for and not from when the recording has been paused.
  That made the pause cancellable and let a spoken command use the microphone that was already open.
- Two rounds of review and a random walk over the state machine (record, hold, Enter, Escape, close, with
  every wait held open at random; 18000 sequences) ended without a stuck state or a lost word. The walk is
  not in the suite: it takes minutes and its stand-ins need as much care as the code.
- Not verified on Windows: the remembered position with more than one monitor, snapping at 480 px,
  the fonts under ClearType, and the microphone.
