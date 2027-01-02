# Working in this repo

## Before you call it done

Run `/review-pr`, with or without a pull request. It declares `context: fork`, so it already runs
in a subagent that cannot see the conversation.

What it does inherit is the brief. A review pointed only at the parts you were already thinking
about inherits your blind spots with them — the state machine and the release pipeline get read
closely while a German button label sits untouched in an English window. Name what you did *not*
look at: every string the user sees, the layout at the shipped window size, and whether the README,
`docs/guide.md` and `docs/settings.md` still describe what the code does.

Act on what comes back before you report, and judge it rather than applying it. A finding can be
correct and still point at the wrong fix; you have the whole picture, the reviewer has one pass.
A finding you disagree with gets an argument in the reply, not silence.

## Build and test

```
dotnet build
dotnet test      # never touches the network
```

The tests that talk to ElevenLabs or spawn the real `claude` cost money per run and are armed
only by the gate:

```
MUMBLR_LIVE_TESTS=1 dotnet test --filter FullyQualifiedName~Live          # both
MUMBLR_LIVE_TESTS=1 dotnet test --filter FullyQualifiedName~LiveElevenLabs
MUMBLR_LIVE_TESTS=1 dotnet test --filter FullyQualifiedName~LiveClaude
```

They exist because the rest of the suite can assert only what mumblr *sends*, never what
ElevenLabs *accepts* or what a model *does* with a prompt — which is how a broken keyterm
encoding shipped past a green build (issue #1). Arm them once after changing a request or a
shipped prompt.

Everything targets plain `net10.0` and builds and tests on Linux. CI on `windows-latest` is the
only real Windows verification — push before you believe a Windows-specific claim.

## Language

**Every string shown in the application window is English** — buttons, labels, status messages,
tooltips, panel headings, units.

Content the app carries keeps its own language: the keyterm list, a transcript, the dictation
file - and the summary Claude writes of an edit, which is about that content (#4). It keeps the
dictation's language wherever it is shown; the text mumblr wraps around it ("Nothing changed.",
"Command failed:") stays English. An instruction is English whoever reads it — a label for the
user, a shipped command or the header prompt for Claude, the note Copy puts in front — and an
instruction to Claude says that the dictation keeps its language, or an English "fix the grammar"
comes back as a translation.

Wording: sentence case, plain verbs, "undo" and not "revert", "clean up" and not "tidy up". The code still says revert
and tidy up.

## The window

Three bands, one column: your voice, the page, Claude. Colour answers one question — who is
writing — and nothing else gets any: red is the user, blue is Claude, amber needs the user. A command
being spoken is still the user, so it is red until the button is let go. Focus, selection and a
finished edit are nobody writing, so they are neutral. Brushes
and control themes are in `Views/Styles.axaml`; a hex value in `MainWindow.axaml` is a mistake.

It is drawn for 480 px and has to hold at 400. `WindowLayoutTests` checks that nothing is cut off
or covered, with the real fonts, but not whether it looks right. Look at it: a headless render
through Skia (`UseSkia()`, `UseHeadlessDrawing = false`, `CaptureRenderedFrame()`) needs no display.
`tools/demo/record.sh` does it that way for the pictures and clips in `docs/assets`: run it when the window
has changed, look at the result, and keep the examples in `tools/demo/sample` neutral - what is in the menu
there is in the picture, and the repo is public.

Code, comments, commit messages, task files and repo docs are English. Comments say *why*; delete
one that only restates the code. Match the density of the file you are editing.

## Versions and releases

**Never write a version number into a file.** MinVer derives it from the git tags: on tag `v0.1.1`
→ `0.1.1`, three commits later → `0.1.2-alpha.0.3`.

A release is made one way and no other:

```
git tag v0.1.2 && git push origin v0.1.2
```

That triggers `.github/workflows/release.yml` — test, publish, Velopack pack, upload of the
portable zip and the installer. The tag is the single source of truth for the assembly version,
the `...` menu and the release page, so they cannot disagree.

- **Something new goes out as a beta first**: `vX.Y.Z-beta.N`, tagged on its branch once CI is green and the
  review is through. The maintainer tries it in real work. Only with their word that it is good does the branch go
  into `main`, by fast-forward, and `vX.Y.Z` after it. What they find until then is the next beta.
- Every workflow needs `fetch-depth: 0`. A shallow checkout has no tags and the build calls itself
  `0.0.0-alpha.0`.
- Merged is not released. Check whether the newest tag is behind `main` before saying a bug is
  fixed for users.
- Update `CHANGELOG.md` in the same commit as the work, not at tag time. `.github/release-notes.sh` makes
  the release body out of the section `## X.Y.Z` of the version in the tag, betas of it included, and
  the release stops when there is none. Start the section with the first change after a release.

## The queue

Follow-up work lives in `docs/plan-queue/` as nocturne task files: `id`, a `# title`,
`## Intent`, `## Acceptance`, optional `## Decisions` and `## Out of scope`. Order comes from the
filename prefix, status from the directory (`done/`, `failed/`, `blocked/`). Run `nocturne lint`
after editing.

Finishing a task: append a `## Log` section and move the file into `done/`, in the same commit as
the code. Log what turned out *different* from the plan — the next task in the track is fed those
lines verbatim.

## Traps this repo has already fallen into

- **Never echo a secret.** `${VAR:-fallback}` expands to the *value* when the variable is set; that
  leaked an API key into a transcript and forced a rotation. Use `${#VAR}` for a length and `-n`
  for a check, nothing else.
- **The API key comes from the environment only** — `ELEVENLABS_API_KEY`, with `XI_API_KEY` as a
  fallback. Never from config, never from the repo. Agent shells are non-interactive and do not
  read `.bashrc`, so source whatever holds it before a command that needs it.
- **Writing `StatusMessage` can erase a standing warning** (`Initialize` and `StopRecordingAsync`
  both did it). Check `IsWarning` before informing, or a real failure becomes a silent one.
- **ElevenLabs keyterms are repeated parameters, never a JSON array.** Batch 1000 x 50 chars,
  realtime 100 terms and 1000 chars over all of them, at most 5 words per term, and `< > { } [ ] \` are forbidden inside a term. One
  bad term kills the whole request, so `KeytermPlanner` drops rather than repairs. What realtime has no room for goes
  into `keyterm_library`, which is an array, belongs into the first audio chunk and nowhere else, and ends the session
  with every model but `scribe_v3_live`.
- **`vpk upload` reads the asset names from its own manifest, not from the directory.** Renaming a
  file between `pack` and `upload` fails with "Could not find file" and leaves a draft release
  holding only the `.nupkg`. Rename on the release afterwards, through the GitHub API —
  `releases.<channel>.json` references only the `.nupkg`, so the installer and the portable zip are free
  to be renamed.
- **Velopack installs a downloaded update at the next start unless told not to**, whatever channel it came
  from. `SetAutoApplyOnStartup(false)` in `Program` is what lets somebody switch away from a pre-release
  that is already on the disk. `UpdateService` names the channels `win` and `win-beta`; they have to match
  `release.yml`, and a name that does not is an empty feed, not an error.
- **`strings` reads ASCII by default and .NET literals are UTF-16.** Plain `strings` reports a
  shipped string as missing when it is there. Use `strings -el`.
- **A shipped default lives on in every `config.json`.** The file is written in full on first
  run, so a changed `DefaultHeaderPrompt` reaches no existing install unless `ConfigMigration`
  knows the fingerprint of the text being replaced. Add it in the same commit, compute it with
  `ConfigMigration.Fingerprint`, and pin it in `ConfigMigrationTests` against the literal old text
  in `ShippedDefaults` — a wrong fingerprint fails nothing and migrates nobody.
- **A default that may change is not written at all.** `copy.note` and the models under `stt` are null in
  the file until somebody sets them, and `Resolve...` supplies the shipped value. Do it that way for a new
  one; the fingerprints above are for what is already out there.
- **`MumblrConfig` keeps keys it does not know** (`Unknown`), because every save rewrites the whole
  file. A removed setting therefore stays in people's files; give a new one a new name rather than a
  retired one's.
- **The prompt goes to `claude` over stdin, never as an argument.** Windows ends a command line at
  32767 characters and a skill can be longer than that alone.
- **Skills are read as text and only from the user's own `.claude`.** `--safe-mode` switches skills
  off together with the hooks that must not touch a dictation, so `/name` cannot be passed through.
  Never offer a repository's own skills: a cloned repo would run its instructions over the dictation.
- **The app is culture-invariant.** `CultureInfo("de").EnglishName` is "de" in here and "German" in a
  console project beside it; that is why `Converters` spells the languages out.
- **AvaloniaEdit stays at 12.0.0 until somebody has looked at a long take.** Later sources cut the
  display of a line past a few thousand characters, and a take is one line.
  `TextEditor.ScrollToVerticalOffset` is an empty body; go through the `ScrollViewer`.
- **`ScrollToEnd` is remembered as "the end", not as a number.** Avalonia re-applies it whenever the
  page grows. `FollowWriting` turns it into a number afterwards.
- **AvaloniaEdit's undo ignores `IsReadOnly`.** Ctrl+Z took words out of a text Claude was working on.
  `LockUndo` in `MainWindow` closes it; anything else that relies on the lock has to be tried, not assumed.
- **`Shutdown` blocks the UI thread.** Awaiting anything there that comes back on it is a deadlock, and a
  fake that finishes synchronously hides that. Wait for a task that uses `ConfigureAwait(false)` instead.
- **An update does not go through `Shutdown`.** Velopack ends the process from inside `ApplyAndRestart`. What has to
  be done before the window goes is done in `InstallUpdate` as well.
- **Settings are saved as a change, not as a config** (`SaveSetting`). The file may have moved on while
  this window was busy, and one that could not be read must not be written at all.
- **iA Writer Quattro's bold file claims weight 400.** In one font collection with the regular it wins
  and sets everything in bold; that is why `Assets/Fonts` has two folders.
- **Test classes that set the API key share a collection** (`ApiKeyCollection`). The environment
  belongs to the process, and a class cleaning up beside another took its key away mid-test.
- **Every herdr server has a focused pane of its own.** Which one the user sees is `selected` in
  `herdr machine list --json` - not in herdr's documentation, only in its output. No `selected`, no guess.
- **`herdr pane send-text` writes bytes, not a paste.** A `\r` in them is Enter. `HerdrPaste` strips every
  control character and puts the paste markers on; nothing goes to a pane around it.
- **A new pane in herdr has the environment of herdr's server,** not of the terminal it is looked at from. After a
  change of `PATH` or of the API key the server has to be started again.
- **Enter for a pane is a call of its own** (`send-keys`), after the paste. Sent right behind it, it arrived
  20 times out of 20 with Claude Code, 30,000 characters included. It goes only to an agent, and to none that is
  `blocked` - but herdr does not call every dialog that: Claude Code's one-time ones can read as `done`.
- **A program in a terminal has no window of its own.** `HerdrWindow` attaches to its console for a moment
  and asks who owns that console's invisible window, which is how Windows Terminal names itself. The processes
  that started it count only when no console of any herdr has a window: Windows Terminal is one process with
  several windows, and herdr's server, which has no console, would lead to the wrong one.
- **The dictation file can change under the window** since its name opens it. `Flush` takes such a change
  in first - except while `claudeHasFile`, when what is in it is a half-finished edit, and that lasts until
  a write has gone through, not until Claude has ended.
- **A size set on a window reaches Windows with the next layout.** Maximized in the same breath, it goes back
  to whatever it was before. `WindowShape.Grow` lays out in between; headless does not show the difference.
- **Without a display, tooltips and popups open inside the window** and take the click meant for what is below.
- **What can be undone is a stack of history entries** (`Stand`). Text and row used to be kept apart and
  matched by their label, and with changes that do not come from Claude the wrong one was undone.
- **The first segment after a stop need not be the last.** ElevenLabs answers the commit with a segment, an empty
  one if there is nothing left, but a pause just before it brings a segment of its own first (`LastWords` in the
  realtime engine). After a close frame it sends nothing more, so the wait has to come before the goodbye, and
  it may hang up without returning one. After a slow connection there are as many segments as pauses in what had
  piled up; then only an empty one or three seconds of silence are the end. A second commit with silence as an end marker does not work: now and
  then the last word comes back twice.
- **The microphone is open before the connection is,** so that nobody talks to a closed one. Both engines take audio
  before `StartAsync`, and whoever ends a take waits for `engineConnecting` first.
- **Whether text is missing is known from `.missing.json`.** A recording with its text has none, except while a take runs:
  nobody writes anything down after a crash. One without text and without a note is from before there were notes; it may
  have been silent, so the start does not mention it. `lost` and `onThePageOnly` are the truth as long as the window is
  open, and `NoteWhatIsMissing` writes them down after every change. A new way for text to go missing has to get into one
  of them. A stretch is crossed out after its text is on the disk, never before.
- **Windows deletes for good what the recycle bin does not take,** and asks nobody when it is told not to ask. `RecycleBin`
  goes through `IFileOperation`, which says for every file beforehand where it is going, and stops it. `SHFileOperation`
  and what .NET has on top of it do not. But a file that is too large for the bin is announced as going there and is gone
  afterwards, so its room is read from the registry first. Measured, and written down nowhere. Only the CI on Windows
  runs the real one (`RecycleBinTests`).
- **What belongs to a dictation goes together or not at all** (`StoredDictation.PutAway`). Without its `.raw.md` a `.wav` is
  a recording whose text is missing, and is offered for transcribing again. Only a page with something typed on it stays
  behind when no word was heard: it is in no list, so nobody could know that it goes.
- **A dictation that is open is held by a named mutex** (`DictationClaim`), not by a file: that would outlive a crash.
  Another computer on the same share does not see it.
- **The window holds its `.wav` open from the first take on.** Letting go of it between two takes looks like the fix for
  players that refuse it, but then the player can hold it when the next take starts, and the recording comes first.
- **A failure of the backend is posted to the UI thread, and the code behind a stop is faster.** Batch says so from
  inside `StopAsync`; To herdr then looked, saw no failure and sent the old text. `CloseEngineAsync` reads
  `SttSession.Reported` right after the stop. A fake that fails any other way does not show it.
- **ElevenLabs refuses a tenth connection at once** ("rate_limited"), and a refused session reads as a
  take without words. Two measurements side by side are enough to get there.
- **`mumblr` in a terminal is `current\bin\mumblr.exe`,** the same dll behind a host for the console (`ConsoleEntry`, and
  the target `PublishConsoleEntry` that builds it). The `mumblr.exe` beside the dll belongs to the desktop: PowerShell
  does not wait for it, and Velopack's stub above it starts `Update.exe`, which starts mumblr, and passes on neither
  output nor exit code. `.github/check-commands.ps1` tries the commands in all four shells, in CI, and nothing but that
  shows that they work. A batch file in its place would not do: PowerShell hands it `D&D` without quotes.
- **What is written to a pipe is UTF-8, to a console whatever that is set to.** The help is ASCII for that reason.
- **Check CLI flags against `claude --help`,** never against memory.
