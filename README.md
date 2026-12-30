<div align="center">

<img src="src/Mumblr.App/Assets/mumblr.png" width="88" alt="" />

# mumblr

**Think out loud, get a prompt. Speech to markdown in the folder you start it from, with edits by
voice or keyboard through your local Claude Code.**

[![ci](https://img.shields.io/github/actions/workflow/status/0xMMA/mumblr/ci.yml?branch=main&label=ci&style=flat-square)](https://github.com/0xMMA/mumblr/actions/workflows/ci.yml)
[![release](https://img.shields.io/github/v/release/0xMMA/mumblr?label=release&style=flat-square)](https://github.com/0xMMA/mumblr/releases/latest)
![platform](https://img.shields.io/badge/platform-windows%20x64-2b6cb0?style=flat-square)
![stack](https://img.shields.io/badge/.NET%2010-Avalonia-512BD4?style=flat-square)

[Releases](https://github.com/0xMMA/mumblr/releases) · [CI](https://github.com/0xMMA/mumblr/actions/workflows/ci.yml) · [Issues](https://github.com/0xMMA/mumblr/issues)

<img src="docs/assets/recording.png" width="400" alt="The mumblr window while recording: the band with the record button is red, and the words still being recognised are tinted." />
&nbsp;
<img src="docs/assets/edited.png" width="400" alt="The same window after an edit by Claude: the text is a structured prompt, and a card says what changed and offers an undo." />

### [Download for Windows](https://github.com/0xMMA/mumblr/releases/latest)

`mumblr-<version>-win-Setup.exe` installs per user and puts `mumblr` on your `PATH`. The portable
zip does not: unzip it and add the folder to `PATH` yourself.

Bring two paid services of your own: an [ElevenLabs](https://elevenlabs.io) key, billed per minute
of audio, and [Claude Code](https://claude.com/claude-code) on your `PATH` if you want the edits. mumblr is free and
talks to those two, and to GitHub for its own updates.

</div>

---

A voice recorder built around one loop: thinking out loud while you develop, and turning that into
text a coding agent can use. It is deliberately narrow - one markdown file in the folder you start
it from, edits handed to your local Claude Code, and the whole text on your clipboard the
moment you ask for it. Nothing stops you dictating a shopping list with it; nothing is optimized for that
either. The roadmap follows the development loop: prompts, notes, commit messages, the things you
say to an agent.

```
mumblr .
```

That creates `dictated-<timestamp>.md` in the current folder and opens a window. Next to it go
`dictated-<timestamp>.wav`, the audio, and `dictated-<timestamp>.raw.md`, what speech-to-text
produced (after the dictionary pass) and nothing an LLM wrote. Talk, press stop, record again,
let Claude edit the result - the files stay on disk for any Claude Code session to read by path,
and **Copy** puts the text on your clipboard when you are actually done.

## The window

Narrow on purpose: it is meant to stand beside your terminal like a sidebar, and it opens where you
last closed it. A wider window gets more air, not more columns. From top to bottom it is the way
the text goes - your voice, the page, Claude - and the colour says who is writing: red is you, blue
is Claude, amber wants something from you.

**Copy** puts the whole text on your clipboard, with one short line in front that tells the reader it
was spoken: `Input from STT:`. An agent that knows this looks for the name you meant instead of
believing the one it was given. The **Dictation note** checkbox under the button switches the line off,
and `copy.note` in the settings file rewords it. It goes with the text when it leaves the window and is
never in the file.

At the bottom:

- **The file name** opens the file in whatever your computer opens markdown with. What you change there
  is on the page when you come back to mumblr, and an undo in **Edits** takes it out again. If you
  went on in both, both are kept as long as they can be told apart; otherwise the page stays, mumblr says
  so, and undo has the other. An editor that still shows an older text and saves it takes the newer
  words off the page with it, and undo brings them back - so let it reload the file first.
- **Clear** empties the page for the next thought. Hold it until it has filled up - a click does
  nothing, and moving off it calls it off. It can be undone like any edit, and what you said stays in the `.raw.md`.
- **The pin** keeps the window in front of all others, so it can float over the terminal it is feeding.
  It is remembered for the next start.

### Into herdr

If [herdr](https://herdr.dev) is installed on the same computer, there is a second button next to Copy.
**To herdr** puts what Copy would take into the pane you are looking at there, also when that pane is
on one of the machines you have connected over SSH. Pressed during a recording it stops the recording
first and waits for the last words.

The text arrives as a paste and stays in the input, and the window herdr runs in comes to the front.
mumblr never presses Enter: you read it over there and send it yourself, with that one key. If you have
gone to another window in the meantime, or begun something new here, you stay where you are. In a terminal with several tabs the window comes to
the front with the tab that was open last. What has arrived is cleared from the page, so that the next
dictation is a message of its own; **Undo** brings it back. An agent that is waiting for an answer gets nothing, because the text would be
taken for the answer. A pane without an agent in it gets the text as one line, so that no shell runs
it line by line.

## Dictating

Your speech becomes the text on the page. Two interchangeable backends, switchable in the window:

| Mode | What it does | Keyterms |
|---|---|---|
| **Realtime** (default) | Scribe v3 Live over a websocket. Text is written as you speak; words still being decided on are shown tinted in their place and are not part of the text yet. | 100, 1000 chars in all |
| **Batch** | Scribe v3, one POST when you stop. Slower to first text, and it knows far more of your keyterms. | 1000, 50 chars each |

`no_verbatim` is on, so filler words and false starts are dropped inside the model. The language is
detected by default (**Any language**), which handles German with English technical terms out of the box. When a
short take in another language throws the detection off, the language picker sets the main language
for the next recording and for spoken commands. In Realtime the other languages in its list
(`stt.languages`) stay allowed next to the one you picked.
Client side there is a deterministic dictionary pass with no LLM involved (`clod code` ->
`Claude Code`).

## Editing with Claude

One field at the bottom, two ways to use it:

- **Type** what should change and press Enter: *delete the last sentence*, *replace X with Y*,
  *shorter*.
- **Hold to speak**, say it, let go. The clip goes through batch STT with the first 100 keyterms -
  more would bill every few seconds of command as 20.

Either way your local `claude -p` edits the file with its own Read/Edit tools. Expect 10-30 s with
Opus at high effort. **Cancel**, or Escape, stops it and leaves the text as it was. A card over the
text says what changed, in the language you dictated in, with an **Undo** that stays for ten seconds
once you are looking at the window. After that it is still in **Edits**, together with every other
change and the way back to your original dictation, exactly as it was transcribed. If an edit fails
or is cancelled, your words are back in the field to run again.

An undo takes back the edit, not what you dictated after it. If you spoke into the middle of what
Claude had written, there is no such place any more, and those words go to the end. The original is
kept in the `.raw.md`
file, which is read-only on disk between appends, so an edit cannot reach it even though Claude has
edit rights in the folder.

Claude is told that the dictation is a speech-to-text transcript. Within the part a command
changes, a misheard word is put back where the context makes clear what you said; two spellings of
a name stay when they could be two people, and nothing outside that part is touched. That comes
from the shipped header prompt (`claude.headerPrompt`) - an edited one keeps whatever you wrote.

### Skills behind the slash

Type `/` and the menu lists what your own Claude Code offers: your skills and commands in
`~/.claude`, then those of the plugins you have enabled. Type on to narrow it down, arrows to
choose, Enter to run, Tab to complete the name and add something first - `/humanizer keep the
last paragraph`. mumblr brings two of its own, always on top:

- **/grammar** fixes grammar, sentence structure and word order and changes nothing else: not the
  content, and not its language. German dictation with English terms comes back as German
  dictation with English terms.
- **/prompt** is the "get a prompt" in the tagline. It shapes the dictation into something you can
  hand to a coding agent - the ask first, then the context you gave, then the constraints - and
  ends with an *Open questions* section holding every gap and contradiction as a question. It
  adds nothing you did not say: a shaping that fills the gaps for you would be inventing
  requirements about a codebase it has never seen.

To reword one, write a skill or a command of the same name (`~/.claude/commands/grammar.md`); it
takes the shipped one's place. Any other markdown file in that folder is a command of your own.

A skill is handed to Claude as text, for this one file: Claude Code's hooks, output styles and
`CLAUDE.md` stay out of it, because a hook that formats edited files would format your dictation.
A skill that wants to run commands or write other files is told to do the part about the text and leave
out the rest. Skills inside the repository you are dictating in are not offered, and there is no switch
for that: they would let a repo you cloned run its own instructions over what you say.

## States

Exactly one writer at a time:

| State | Editor | Writer |
|---|---|---|
| **Idle** | free | you |
| **Recording** | locked | STT, appending at the marker set when recording started |
| **Commanding** | locked | `claude -p`, buffer reloaded from disk afterwards |

Starting a command while recording pauses the recording and resumes it when the command is done.

While recording, the window title says so and the taskbar button flashes whenever mumblr is not
the window in front. A recording forgotten behind the IDE keeps the microphone open and the meter
running; the flash is for the one state only you can end.

## Setup

The ElevenLabs key comes from the environment only, never from a config file or the repo:

```powershell
setx ELEVENLABS_API_KEY "your-key"    # XI_API_KEY also works
```

`claude` must be on your `PATH` for the edits.

The installer adds mumblr to your user `PATH` and removes it again on uninstall, so `mumblr .`
works from any folder. A `PATH` change only reaches new terminals - the one you installed from
still will not find it. For the portable build, add the folder you unzipped to `PATH` by hand:

```powershell
$dir = "C:\where\you\unzipped"
[Environment]::SetEnvironmentVariable('Path', "$([Environment]::GetEnvironmentVariable('Path','User'));$dir", 'User')
```

Everything else lives in `%APPDATA%\mumblr\config.json` (**Settings file** in the `...` menu opens
it; save it and mumblr follows). A file that cannot be read is never written over: mumblr says so,
carries on without it, and picks it up once you have fixed it. One file, shared by every window:
`mumblr .` is meant to be run per repo folder, and a setting changed in one window reaches the others
by itself. A change that arrives during a recording or a running command waits for it to end rather
than swapping the microphone underneath it.

| Setting | Meaning |
|---|---|
| `microphoneDeviceId` | The chosen capture endpoint. mumblr never falls back to the Windows default; if the device is gone it asks. |
| `sttMode` | `Realtime` or `Batch` |
| `keyterms` | Priority ordered. The head of the list survives the realtime limit of 100 terms and 1000 characters in all. A term carrying `< > { } [ ] \` or more than five words is dropped - ElevenLabs refuses the whole request over one bad term. Past 100 terms every batch request is billed as at least 20 seconds, and keyterms carry a 20% surcharge; spoken commands therefore send only the first 100. |
| `dictionary` | Literal replacements applied to committed text |
| `copy` | `speechToTextNote` (the **Dictation note** checkbox), `note` (your own wording for the line) |
| `hotkeys` | `enabled` (switched in the `...` menu, off on a fresh install), `toggleRecording`, `copy`, `revertCommand` (undo), `commandHoldKey` |
| `claude` | `model`, `effort`, `headerPrompt`, allowed/disallowed tools, timeout |
| `alwaysOnTop` | The pin. Read when a window opens. |
| `updates` | `preReleases` (switched in the `...` menu; unset follows the build you installed) |
| `stt` | `realtimeModel` and `batchModel` (unset for the ones mumblr ships with; `scribe_v2_realtime` and `scribe_v2` are the older ones), `noVerbatim`, `languageCode` (what the language picker chose, unset for any language), `languages` (what it offers; with a language picked, Realtime also allows the others in it), base URL, VAD silence threshold, `keytermsEncoding` |

Two settings are deliberately not in the file. `ELEVENLABS_API_KEY` (or `XI_API_KEY`) carries the
transcription key, and `MUMBLR_GITHUB_TOKEN` lets the updater read the release feed of a private
repository. Both come from the environment only, never from config and never from the repo.

Default hotkeys: `Ctrl+Alt+Space` record, hold `Ctrl+Alt+D` for a command, `Ctrl+Alt+C` copy,
`Ctrl+Alt+Z` undo. They work while your IDE or terminal has focus - which is the point, and
also the risk: a chord that collides with a game or another tool starts a recording you did not
want. So a fresh install starts with them **off**: the buttons do everything, and **Turn global
hotkeys on** in the `...` menu is there once you have decided you want them. While they are on, the
bottom of the window says **Hotkeys on**, and a click there turns them off again, unregistering the
chords and removing the keyboard hook. The state is saved either way. An upgrade keeps whatever you
had.

### Updates and pre-releases

mumblr looks for an update when it starts and when you ask it to in the `...` menu. It downloads what
it finds and installs it when you press the button, not before.

A normal release (`v0.2.1`) is stable; one tagged `v0.2.1-beta.1` is a pre-release, with `-win-beta-`
in its filename. **Switch to pre-releases** in the `...` menu offers you the newest of both, so you also
get the stable release that ends a round of betas. **Switch to stable releases** offers the way back:
the latest stable release, even though it is older than the pre-release you are running. You can also
stay, and get the next stable one when it is out. Until you use the switch, the build you installed
decides.

Going back to 0.3.2 has two catches: it has no switch, so the next pre-release is a download by hand
again, and it drops the settings it does not know: the wording of the dictation note, the pin, a
transcription model you picked, and this switch.

## What it deliberately is not

- No wake word and no hands-free control - you press something to record.
- No faked keystrokes into other applications. The output is a file, the clipboard, and with herdr a
  paste that waits for your Enter.
- No diarization and no long recordings. It is built for a few minutes of thinking out loud.
- No prompt library. What Claude Code already has behind its `/` is behind this one too.
- No cloud LLM inside the app. The only model that touches your text is the Claude Code you
  installed yourself.
- No editing while a recording runs - one writer at a time, by design. See the state table above.

## Compliance

Audio is stored by ElevenLabs on standard tiers, not just processed. Accepted risk - so do not
dictate anything that could not go into an external prompt: no credentials, no customer names, no
ticket internals. LLM processing happens only through the locally installed Claude.

Two hosts are contacted, and no others. ElevenLabs receives the audio. GitHub is asked for the
release feed at startup and when you check for updates - that request carries no
dictation, only a version check. There is no telemetry. **To herdr** hands the text to the `herdr` on
your computer, which takes it to the machine you are connected to there.

## Building

```
dotnet test
dotnet publish src/Mumblr.App/Mumblr.App.csproj -c Release -r win-x64 --self-contained -o publish
```

`dotnet test` never touches the network. The handful of tests that do talk to ElevenLabs or run the
real `claude` are armed separately, because they cost money on every run:

```
MUMBLR_LIVE_TESTS=1 dotnet test --filter FullyQualifiedName~Live
```

They exist because the rest of the suite can only assert what mumblr sends, not what comes back -
which is how the keyterm encoding shipped broken past a green build.

| Project | What it holds |
|---|---|
| `src/Mumblr.Core` | State machine, STT interface and backends, audio pipeline, config, skills, `claude -p` invocation. Platform independent and unit tested. |
| `src/Mumblr.App` | Avalonia UI with AvaloniaEdit, WASAPI capture, Win32 hotkeys, Velopack. |
| `test/Mumblr.Core.Tests` | Core unit tests |
| `test/Mumblr.App.Tests` | Headless Avalonia tests over the view model and the real window |

The STT interface exists so a local backend (Whisper, Parakeet, CPU, batch) can be dropped in later
without touching the UI.

Releases are built by GitHub Actions on Windows and packaged with Velopack: tag `vX.Y.Z` and push.

The text is set in [iA Writer Quattro](https://github.com/iaolo/iA-Fonts), everything around it in
[IBM Plex Sans](https://github.com/IBM/plex), both under the SIL Open Font License; the licences are
in the `licenses` folder beside the app.
