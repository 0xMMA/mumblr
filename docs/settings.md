# Settings

## The keys, from the environment

```powershell
setx ELEVENLABS_API_KEY "your-key"    # XI_API_KEY also works
```

Two settings are deliberately not in the settings file. `ELEVENLABS_API_KEY` (or `XI_API_KEY`) carries
the transcription key, and `MUMBLR_GITHUB_TOKEN` lets the updater read the release feed of a private
repository. Both come from the environment only, never from config and never from the repo.

## The window

**Settings** in the `...` menu. There is nothing to confirm: a tick or a choice counts at once, a text when you
go on to the next field or close the window.

<img src="assets/settings.png" width="400" alt="The settings, open at Words: a list of keyterms, and below it a table with what speech-to-text writes and what you mean." />

- **Words** - *Keyterms* are names and terms you say, spelled the way you want them. mumblr sends them along with
  the audio, so that they are heard in the first place. *Replacements* are for what comes out wrong all the
  same: on the left what it writes, on the right what you mean. Both can be kept
  [from the terminal](guide.md#in-the-terminal) too, by you or by your agent.
- **Dictation** - the languages the picker offers, whether filler words stay, and the line that goes in front of
  the text when it leaves the window.
- **Zen mode** - whether **To herdr** presses Enter there ([more](guide.md#zen-mode)).
- **Hotkeys** - on or off, and which keys.
- **Claude** - the model and the effort for the edits.

## The settings file

All of that and a few more live in `%APPDATA%\mumblr\config.json` (**Open the file** in the settings;
save it and mumblr follows). A file that cannot be read is never written over: mumblr says so, carries
on without it, and picks it up once you have fixed it. One file, shared by every window: `mumblr .` is
meant to be run per repo folder, and a setting changed in one window reaches the others by itself. A
change that arrives during a recording or a running command waits for it to end rather than swapping
the microphone underneath it.

| Setting | Meaning |
|---|---|
| `microphoneDeviceId` | The chosen capture endpoint. mumblr never falls back to the Windows default; if the device is gone it asks. |
| `sttMode` | `Realtime` or `Batch` |
| `keyterms` | Priority ordered. Realtime expects the head of the list all the time, 100 terms and 1000 characters in all. Up to 10,000 more go along as a library, which ElevenLabs looks into when it hears something like one of them; `scribe_v2_realtime` has none and does without them. Batch takes the first 1000. A term carrying `< > { } [ ] \` or more than five words is dropped - ElevenLabs refuses the whole request over one bad term. Past 100 terms every batch request is billed as at least 20 seconds, and keyterms carry a 20% surcharge; spoken commands therefore send only the first 100. |
| `dictionary` | Replacements applied to committed text, in whatever case. An entry is found as a word, not inside a longer one. An empty right side takes the word out. Two forms of a name are found as well, if it begins with a capital: with an s at the end ("Bridogs" for `bridog`), and with a hyphen for every space ("Cloud-Code-Fenster" for `cloud code`). The s counts from five letters on, four in the last of several words, and not if one of the two sides ends in s, ß, x or z, or the right one in ch or sh. An entry for exactly the part that is changed comes first: `postgres` -> `Postgres` keeps it away from `postgre`, in "Postgres-Server" too |
| `copy` | `speechToTextNote` (the **Dictation note** checkbox), `note` (your own wording for the line) |
| `hotkeys` | `enabled` (switched in the `...` menu, off on a fresh install), `toggleRecording`, `copy`, `revertCommand` (undo), `commandHoldKey` |
| `claude` | `model`, `effort`, `headerPrompt`, allowed/disallowed tools, timeout |
| `zen` | `pressEnter` (off unless you switch it on): **To herdr** presses Enter as well, in Zen mode |
| `alwaysOnTop` | The pin. Read when a window opens. |
| `updates` | `preReleases` (switched in the `...` menu; unset follows the build you installed) |
| `stt` | `realtimeModel` and `batchModel` (unset for the ones mumblr ships with; `scribe_v2_realtime` and `scribe_v2` are the older ones), `noVerbatim`, `languageCode` (what the language picker chose, unset for any language), `languages` (what it offers; with a language picked, Realtime also allows the others in it), base URL, VAD silence threshold, `keytermsEncoding` |

## Hotkeys

Default hotkeys: `Ctrl+Alt+Space` record, hold `Ctrl+Alt+D` for a command, `Ctrl+Alt+C` copy,
`Ctrl+Alt+Z` undo. They work while your IDE or terminal has focus - which is the point, and also the
risk: a chord that collides with a game or another tool starts a recording you did not want. So a
fresh install starts with them **off**: the buttons do everything, and **Turn global hotkeys on** in
the `...` menu is there once you have decided you want them. While they are on, the bottom of the
window says **Hotkeys on**, and a click there turns them off again, unregistering the chords and
removing the keyboard hook. The state is saved either way. An upgrade keeps whatever you had.

## PATH

The installer adds mumblr to your user `PATH` and removes it again on uninstall, so `mumblr .` works
from any folder. A `PATH` change only reaches new terminals - the one you installed from still will
not find it. A pane in herdr gets the `PATH` that herdr was started with, a new one as well: run
`herdr server stop`, which ends what is running in its panes, and start herdr from a new terminal.

For the portable build, add `current\bin` in the folder you unzipped to `PATH` by hand. The
`mumblr.exe` further up opens the window as well, but does not know which folder you are in, and has no
answer to [a command](guide.md#in-the-terminal):

```powershell
$dir = "C:\where\you\unzipped\current\bin"
[Environment]::SetEnvironmentVariable('Path', "$([Environment]::GetEnvironmentVariable('Path','User'));$dir", 'User')
```

## Updates and pre-releases

mumblr looks for an update when it starts and when you ask it to in the `...` menu. It downloads what
it finds and installs it when you press the button, not before.

A normal release (`v0.2.1`) is stable; one tagged `v0.2.1-beta.1` is a pre-release, with `-win-beta-`
in its filename. **Switch to pre-releases** in the `...` menu offers you the newest of both, so you
also get the stable release that ends a round of betas. **Switch to stable releases** offers the way
back: the latest stable release, even though it is older than the pre-release you are running. You can
also stay, and get the next stable one when it is out. Until you use the switch, the build you
installed decides.

Going back to 0.3.2 has two catches: it has no switch, so the next pre-release is a download by hand
again, and it drops the settings it does not know: the wording of the dictation note, the pin, a
transcription model you picked, and this switch.
