---
id: 258-commands
track: main
---

# An agent keeps the list of keyterms

## Intent
Somebody dictates to a Claude Code that knows their campaign. It sees that the same name comes out wrong again and again,
and it is the one to write it down. For that it needs a command that explains itself, and no settings file to edit.

## Acceptance
- [x] `mumblr -?`, `-h` and `--help` explain the program and its commands, and what an agent can do with them.
- [x] Keyterms can be listed, added and removed, and so can replacements. No window opens for it.
- [x] An open window follows, and a settings file that cannot be read is left alone.
- [x] PowerShell 7 and 5.1, cmd and Git Bash wait for the answer, get to read it and the exit code. Checked in CI.
- [x] `mumblr .` opens the window without the terminal waiting for it.

## Decisions
- `mumblr replacements add` and not `mumblr replace`, as it was sketched: both lists have the same three verbs, and there
  is less to explain.
- A word of the same letters in another case is a correction and not a second entry.
- An option that does not exist is an error. It used to open a window.
- No command for the other settings. Nobody has missed one yet.

## Out of scope
- An agent on another computer. The list is where mumblr is.

## Log
- PATH pointed to Velopack's stub. It starts `Update.exe` and ends, so neither text nor exit code ever came back from
  there. PATH now has `current\bin`; the installer and the next update put it in the place of the old entry. A terminal
  from before the update still has the old one: the commands do their work there and say nothing. The same goes for every
  pane of a herdr that was running before, new ones included, which came out in the first test of the beta on Windows.
- The stub also lost the folder: it goes through `Update.exe`, which starts mumblr in its own. So `mumblr .` of an
  installed mumblr had always written to the documents, and nobody had noticed. It writes where it is told to now.
- The first change of PATH for everybody: what is in there as a variable stays one, which it did not before.
- An agent runs several at once. They wait for each other (`ConfigStore.Change`), or the last one would write its own
  copy over what the others have added.
