---
id: 220-edit-only-the-dictation
track: main
---

# Let Claude edit the dictation file and nothing else

## Intent
`Edit` is allowed without a path, so only the prompt keeps a command to the one file. That was fine while every instruction came from the user or from mumblr. With the `/` menu the text of a
plugin somebody else wrote goes in as well, and "leave that part out" should not be the only thing
between it and the rest of the folder.

## Acceptance
- [ ] `Edit` is limited to the dictation file, with a rule the installed `claude` accepts
      in `--allowedTools` (check `claude --help` and the permission docs, not memory).
- [ ] A live test asks for a change to a second file in the same folder, and that file is unchanged while
      the dictation is edited.
- [ ] It works on Windows, with a drive letter, a space and an umlaut in the path. A rule that does not
      match refuses every edit, which is worse than what it prevents - so this is tried by hand on Windows
      before it ships.
- [ ] A tool list the user has changed in the settings file is left as it is.
- [ ] README says "cannot" where it says "is told to" now.

## Out of scope
- Reading: a skill may need its own reference files.
