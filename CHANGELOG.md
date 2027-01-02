# Changelog

What changed for somebody who uses mumblr, newest first. The section of a version is the text of its
release.

## 0.7.0

- **Recordings can be deleted.** In **Recordings** in the `...` menu, **Delete** takes the one you have picked, and **Clean
  up** everything older than a week, or all there is. Before that it says how many they are, how much space they take and
  how many still lack their text; those stay when you take the old ones. The empty files of earlier versions go too.
- **All of it goes to the recycle bin.** Where there is none, on a network drive for example, or too little room in it,
  nothing is deleted.

## 0.6.0

- **mumblr answers in the terminal.** `mumblr --help` explains it and its commands, `-?` and `-h` as well. It used to
  open a window.
- **Keyterms and replacements can be kept from there:** `mumblr keyterms add "Vallaki"`, and the same with `remove`, or
  with nothing to list them; `mumblr replacements add "Wallachie" "Vallaki"` for what still comes out wrong. An open
  window follows by itself. It is made for the agent that gets your dictation and notices that a name is wrong again:
  [what to tell it](https://github.com/0xMMA/mumblr/blob/main/docs/guide.md#let-your-agent-keep-the-list).
- **`mumblr .` writes into the folder you are in.** That is what it was always said to do, but an installed mumblr never
  learned which folder that was and put everything into `mumblr` in your documents. If you would rather have it there,
  start it from the taskbar or the start menu.
- Open a new terminal after the update. In an old one the commands are silent, and `mumblr .` is as it was. With herdr a
  new pane is not enough, it has to be [started again](https://github.com/0xMMA/mumblr/blob/main/docs/settings.md#path).
  If you use the portable version, put `current\bin` on your `PATH` instead of the folder above it.

## 0.5.1

- **A dictation outlives speech-to-text.** When your ElevenLabs credits run out or the connection breaks, mumblr
  says so at once, in Zen mode too, and that your words are safe: it goes on recording into the audio file.
  Afterwards **Transcribe again** puts the text where it belongs, and can be pressed again if it does not work yet.
  **Open folder** shows you the file.
- **The microphone is open as soon as you press Record,** and no longer waits for the connection. What you say in the
  meantime is transcribed once it is there. If ElevenLabs cannot be reached, or does not answer for ten seconds,
  the recording goes on without the text. Until now Record gave up, and whoever was not looking talked to nobody.
- **With the Batch model, To herdr and Copy in Zen mode no longer go ahead with the old text** when the recording
  they ended could not be transcribed.
- **Open folder** is in the `...` menu, for when you started mumblr from the taskbar and wonder where the files
  went. That is `mumblr` in your documents.
- **Recordings,** in the `...` menu: everything that was recorded in this folder, with how it begins. What is without
  its text stands out and can be transcribed from there, also when its window has long been closed and your credits are
  only back next month. mumblr tells you at the start when something is missing. Any recording can be played, copied or
  put on the page from there.
- A window that is closed in the middle of a recording, or crashes, no longer keeps to itself that the text did not come:
  it is in that list.
- **No empty files left behind.** A window you close on an empty page takes its empty `.md` with it, and so does an
  update. The audio and the `.raw.md` stay. What is lying there already stays as well for now.
- A full disk no longer takes the text with the audio, and the audio file is whole up to the last seconds even if
  mumblr is killed.
- **Replacements also find a name with an s and with hyphens.** With `bridog` -> `Bridork`, "Bridogs" becomes
  "Bridorks", and with `cloud code` -> `Claude Code`, "Cloud-Code-Fenster" becomes "Claude-Code-Fenster". This
  goes for the entries you have already, but only where the word begins with a capital, and for the s from five
  letters on. If it takes something for a name that is none, give exactly that part an entry of its own. A compound
  in one word needs one, too.
- **A long list of keyterms counts to the end in Realtime.** It used to stop after the first 100, or after 1000
  characters, and the rest was left out. Now ElevenLabs gets up to 10,000 more as a library and looks into it when it
  hears something like one of them. There is nothing to switch on. What you say most belongs at the top of the list all
  the same. Not with the older `scribe_v2_realtime`, if you have picked that.
- **mumblr and Claude are keyterms on a fresh install,** so that it understands these two names. An existing settings
  file keeps its own list; add them under **Settings**, **Words** if you say them.

## 0.5.0

- **Zen mode.** The button beside the pin makes the window one row: **Record** and **To herdr**, no title bar,
  in front of everything else. It starts in the corner at the bottom right, you can drag it anywhere, and it
  comes back to that place, also after a restart. The arrows at its end bring the whole window back. Without
  herdr there is **Copy** in its place, which ends the recording and clears the page as well.
- **To herdr can press Enter for you**, in Zen mode and only if you switch it on in the settings. The button
  shows it then. Your words go to the agent as they were heard. A pane without an agent gets no Enter, and
  neither does one that is asking you something, as far as herdr can tell.
- **Settings have a window.** Keyterms, replacements, languages, the dictation note, Zen mode, hotkeys and
  Claude's model, under **Settings** in the `...` menu, without JSON. Everything is saved as you go. The file is
  still there and has a few more.
- Tooltips stand beside what they explain. At the bottom of the screen they could open under the pointer and
  take the click.

## 0.4.1

- **To herdr says what it is waiting for.** Pressed during a recording, the button reads **Writing...** until
  the last words are there, and only then **Sending...**. Enter does something once the text is over there;
  pressed too early, it does nothing in mumblr either.
- **The text is in herdr sooner** when you are looking at another machine there. mumblr asks which pane it is
  while the last words are still being written, and not afterwards.
- **A complete recording is no longer reported as failed.** Now and then ElevenLabs hangs up instead of saying
  goodbye. mumblr took that for an error, and **To herdr** then held the text back.
- **A recording without its end is.** If the last words do not arrive, or ElevenLabs ends the session early,
  the window says so, and **To herdr** does not send half a text.

## 0.4.0

The window is new. It is narrow now, made to stand beside a terminal, and it opens where you last
closed it.

- **One field instead of the buttons.** Type what Claude should change and press Enter, or hold the
  button in the same place and say it. A `/` lists the skills and commands of your own Claude Code,
  with `/grammar` and `/prompt` on top - those are the two buttons that were there before.
- **A newer transcription model.** Realtime uses Scribe v3 Live now and Batch Scribe v3, at the same
  price. In a small comparison - synthetic voices, German developer talk with English terms - Realtime
  got about 30% fewer words wrong than before and Batch about 15%. A model you typed into the settings
  file yourself stays; `realtimeModel` and `batchModel` under `stt` pick another one. Realtime also takes
  100 keyterms instead of 50.
- **herdr is a keyterm on a fresh install.** An existing settings file keeps its own list; add it under
  `keyterms` if you say the word.
- **To herdr.** With [herdr](https://herdr.dev) installed, a button next to **Copy** puts the text into
  the pane you are looking at, on whichever machine it is. During a recording it stops and sends in one
  press. It arrives as a paste, and herdr's window comes to the front, so all that is left is Enter.
  The page is cleared for the next one, with an undo.
- **A pin** at the bottom keeps the window in front of the others.
- **Clear** at the bottom empties the page. It wants to be held for a moment, and it can be undone.
- **The file name opens the file.** What you change in the other program is on the page when you come
  back. Until now the next save would have written over it.
- **Copy says that the text was spoken.** One short line in front tells the reader that it went through
  speech-to-text. On from the start; the **Dictation note** checkbox under **Copy** switches it off, and
  `copy.note` in the settings file rewords it. The file itself never gets it.
- **An edit shows up, offers an undo and leaves.** What Claude changed appears over the text for ten
  seconds, counted from when you are back at the window. The whole list is under **Edits**, where
  **Restore** returns your original dictation (it was called Raw).
- **A running edit can be cancelled.** **Cancel** or Escape stops Claude, leaves the text as it was
  and puts your words back into the field.
- **Undo leaves later words alone.** What you dictated after an edit used to disappear with it. Where the
  edit can no longer be told from what came later, your words go to the end and mumblr says so.
  A command that failed or changed nothing no longer costs an undo step either.
- **Words appear where they belong.** What is still being recognised is shown tinted inside the text
  instead of in a line of its own, and long takes stay in view while they are written.
- **A failed command comes back into the field,** typed or spoken, to run again or to change.
- **Long skills work on Windows.** The instruction goes to `claude` over stdin; as an argument it
  would have hit the length Windows allows a command line.
- **Stable or pre-releases, your pick.** The `...` menu switches between them and looks at once. On a
  pre-release, switching to stable offers the way back to the latest stable release. An update is
  installed when you press the button; one that was downloaded used to install itself at the next start.
  It comes back in the folder you were in, and it no longer closes other mumblr windows under you: it
  asks you to close them first. Going back to 0.3.2 drops the settings 0.3.2 does not know.
  **This one update is still done by the version you have,** so close your other mumblr windows before it,
  and start mumblr again in your folder if the new window opens in `Documents\mumblr`.
- **Gone:** the Prompts, Config, reload and refresh buttons, the state badge and the status bar. The
  microphone list is up to date whenever you open it, settings and the switch for the hotkeys are in
  the `...` menu, and a saved settings file is picked up by itself, as before.

Fixed along the way:

- Closing the window during a recording could hang mumblr before the last words were in the file. They
  are written now; in Batch, mumblr stays in the background for up to a minute until the upload has
  answered. Closing it while Claude is editing stops the edit and keeps your text.
- A settings file with a typo in it is left alone until you have fixed it. The next setting you changed
  used to write the defaults over it, and so did opening it from the window.
- A setting changed during a recording no longer throws away an edit to the settings file that was
  waiting for the recording to end.
- Stopping while a recording was reconnecting after a command could leave the microphone open.
- A command given right after **Stop** waits for the last words instead of losing them, and what you say
  while a recording is still being paused for a command is part of the command.
- A dictation file held by a sync client or a virus scanner no longer locks the window.
- Ctrl+Z no longer changes the text while it is locked.
- The microphone's sound is filtered before it is brought down to the 16 kHz that ElevenLabs gets. The
  hiss of an s used to fold back into it as a tone that nobody made.

**If you wrote prompts of your own:** the files in `%APPDATA%\mumblr\prompts` are not read any more
and are not touched. Move one to `%USERPROFILE%\.claude\commands` and it is a command under its file
name - `shorter.md` becomes `/shorter`, here and in Claude Code itself. Coming straight from 0.2, your own
commands are still in `config.json` under `prebuiltCommands`: save the text of each as such a file.

Also new since 0.3.2:

- **A picked language no longer stands alone in Realtime.** The language you pick is the main one, and
  the other languages in the list now go along as explicitly allowed. **Any language**, which was called
  auto, is unchanged and still open to every language.
- **Spoken commands no longer bill like twenty seconds.** A command clip sent the whole keyterm
  list, and past 100 keyterms ElevenLabs bills every request as at least 20 seconds. Commands now
  send the first 100; your dictation still gets the full list. Nothing changes if you have 100 or
  fewer.

## 0.3.2

- **Commands know the text came through speech-to-text.** Claude was told that the spoken command
  might be garbled, but not that the dictation itself was a transcript - so "change nothing about
  the content" in Grammar could protect a misheard "Klod Kode" as if you had said it. A command now
  restores what you said where the context makes it clear, in the part it was asked to change and
  nowhere else: "delete the last sentence" still touches only the last sentence. Two spellings of
  a name are left alone when they could be two people. Your header prompt follows unless you have
  edited it.

## 0.3.1

- **The summary of a command speaks your language.** The one line in the command log that says
  what an edit changed was always English, even over German dictation - a sentence about your text
  in a language your text is not in. It now comes back in the language you dictated in, and stays
  there after a translation. Your header prompt follows unless you have edited it; an edited one is
  left alone.
- **A fresh install starts with the global hotkeys off.** A chord that collides with a game or
  another tool starts a recording nobody wanted, and nobody has chosen the chords on a first run.
  The buttons do everything; the **hotkeys** toggle in the status bar turns the chords on once you
  want them, and its tooltip names them. An existing install keeps whatever it had.
- A `config.json` that cannot be read no longer turns the hotkeys back on. The session runs on
  defaults until the file is fixed, and those defaults now keep the chords off - a stray comma in a
  file that said off used to register the keyboard hook anyway.

## 0.3.0

- **The version button says what it is doing.** Checking for an update downloads it as part of
  answering, and for a build this size that is the long part - minutes on a slow line. The button
  read the running version throughout, so the only thing to do with it was press it again and
  wonder why nothing happened. It now reads "checking...", then counts the download up, then
  offers to install and restart. A press while it is working is ignored rather than starting a
  second one, and an update that has gone missing since it was downloaded says so instead of
  answering with nothing at all.

- **The command buttons are your files now.** Every markdown file in `%APPDATA%\mumblr\prompts`
  is a button above the command log. Add one, edit one, delete one - the buttons follow without a
  restart, and the file is plain text you own rather than a string inside `config.json`. The new
  **Prompts** button in the toolbar opens the folder.
  Frontmatter names the button and places it (`label`, `order`); everything below is what goes to
  Claude. Both keys are optional.
- **Your existing buttons move across on the first run.** Whatever `prebuiltCommands` held becomes
  files, text unchanged, in the order you had them - a prompt you edited arrives exactly as you
  left it. The key then leaves `config.json`, so there is one place to edit a prompt instead of
  two. Deleting a file keeps it deleted; deleting the whole folder, or pressing **Prompts** when
  there is none, is how you ask for the shipped two back.
- The directory is the only source, and it is deliberately not configurable: a prompt is handed to
  `claude -p` with permission to read and edit your dictation, so a prompt folder inside a
  repository would let a repo you cloned run its own instructions over what you say.

## 0.2.2

- **Stop is no longer swallowed by the command you press right after it.** Stopping a realtime
  recording waits for the last segment, or up to five seconds. A command started inside that
  window - the everyday "stop, then Grammar" - reached the session first, and when it finished it
  put the recording back on: the microphone ran on and the taskbar started flashing again over a
  take you had ended. Both presses are honoured now. The command runs, and the take ends when it
  is done.
- **A setting changed in one window reaches the others.** `mumblr .` is meant to be run per repo
  folder, and all those windows share one `config.json`. Picking a microphone in the second window
  used to reach the first only on a restart - and whichever window saved last quietly won. The
  file is watched now. A change that arrives during a recording or a running command is applied
  when that ends, never underneath it.
- **Preview builds.** Releases tagged `-beta.N` are marked as pre-releases and carry `-win-beta-`
  in their filenames. They update independently of the stable ones: install a preview build to get
  previews, install a stable one to go back. There is no switch in the window, and your config is
  untouched either way.

## 0.2.1

- **The toolbar no longer cuts off its last control.** It was a fixed grid of columns, so anything
  that did not fit was simply clipped - on a narrow window, or a wider system font, the reload
  button next to Config lost its right edge. The bar wraps onto a second line now instead of
  clipping, at any width, and the window starts at 1280x760 rather than just wide enough.
- **Every control in the toolbar says what it does.** Record, the hold button, Copy, the
  microphone picker, the level meter, the STT and language pickers and both config buttons carry
  a tooltip. The ones bound to a hotkey name the chord - and only while that chord is actually
  registered, so the tip stops naming it when the hotkeys are switched off.
- **Stopping no longer takes over your clipboard.** It used to copy the whole buffer on every
  stop. But a take is rarely one recording: you stop, think, record again, and run a command over
  the result - so the copy fired again and again, each time overwriting whatever you were holding
  with a version you had not asked for. Copy is now only the **Copy** button and its hotkey, used
  once, when the text is actually done. The file on disk is still written on every stop, so
  nothing is ever at risk.
- **The hold-to-talk button reads "Hold to edit".** It says what happens to the text rather than
  naming the channel it runs on.

## 0.2.0

- **The Prompt button.** The tagline promised a prompt and the tool delivered a transcript. The
  second shipped button shapes the dictation into a prompt for a coding agent - the ask first,
  then context, then constraints, then an *Open questions* section with every gap and
  contradiction as a question. It keeps your words and your language and adds nothing you did
  not say.
- **The raw dictation is always one click away.** Everything speech-to-text produces is also
  appended to `dictated-<timestamp>.raw.md`, which carries the read-only attribute between
  appends so a command's Edit cannot land on it. The **Raw** button next to Revert puts it back
  into the buffer, whatever the commands did since - snapshotted first, so Revert undoes that
  too.
- **The shipped Grammar command is English**, like the prompt sent with every command. Neither
  names a language any more: the rule is that the result is in the language the file is in, and a
  technical term stays in the language you used it in. German dictation comes back German. An
  existing `config.json` that still holds the shipped text of an earlier version is updated on
  the next start; a prompt you edited yourself is left alone.
- **One click turns the global hotkeys off.** The hotkeys work while another window has focus by
  design, so a chord that collides with a game, a screen share or another tool could start a
  recording in the background. The **hotkeys** button in the status bar unregisters every chord
  and removes the keyboard hook; the buttons keep working, and the state survives a restart.
- **A running recording is visible from the taskbar.** The title reads "● Recording - mumblr" and
  the taskbar button flashes whenever the window is not in front, until you come back or stop.
  Tab into the IDE, get absorbed, and the recording no longer runs on unnoticed by the minute.
- **Pick the transcription language in the window.** A LANG picker next to the STT mode offers
  auto and the codes from `stt.languages` (de and en to start with) and applies to the next
  recording and to spoken commands. The status bar shows the pick whenever it is not auto.
- A hand-edited `null` anywhere in `config.json` now means the default instead of a crash on
  start, and the config is written atomically, so two mumblr windows sharing it cannot read a
  half-written file.

## 0.1.6

- **`claude -p` runs with the customization layer off** (`--safe-mode`). Until now your own hooks
  fired over the dictation file: a PostToolUse hook that formats or lints edited files would
  reformat a paragraph of spoken German, and an output style would rewrite the summary the log
  shows. The prompt could only ask for that to be ignored; the flag enforces it.
- **A command that changed nothing says so.** claude can succeed and still do nothing - ask a
  question, decide there is nothing to change - and the log reported that as "done".
- The prompt sent with each command was rewritten. It no longer forbids what the tool cannot do
  anyway, and it now says the things nothing else enforces: the command came through
  speech-to-text and may be garbled, there is nobody to ask, and the summary should say what
  changed rather than repeat the request.

## 0.1.5

- **The installer puts `mumblr` on your `PATH`.** It did not, and neither did unzipping the
  portable build, so the one command the whole app exists for - `mumblr .` in a repo folder -
  answered "The term 'mumblr' is not recognized". Uninstalling removes the entry again. Open a new
  terminal after installing.
- The status line is no longer squeezed out by the hotkey hint next to it, and both carry a
  tooltip with their full text. The window can no longer be resized until the toolbar's right-hand
  controls leave the screen.

## 0.1.4

- **A key press on the command key while another command was running derailed it.** The release
  ended whatever command happened to be active - not the one it started - marking it failed,
  unlocking the editor and resuming dictation underneath a claude call that was still writing to
  the file. A second one could start a second transcription backend on top of the first.
- **A hold shorter than the pause it triggers is no longer swallowed.** Stopping the realtime
  backend takes up to five seconds; a quick press and release fell entirely inside that window and
  left the session stuck with the microphone running.
- **Copy is refused while claude is editing the file.** It flushed the buffer straight over the
  edit in progress.
- The prebuilt command button is called **Grammar**, not "Grammatik". The window is English; the
  command it sends is still German, because the text it edits is. A `config.json` written by an
  earlier version keeps the old label - rename it there, or delete the entry and let it be
  recreated.
- The update button says it will restart, and refuses to while a command is running.
- The command log keeps the effort next to the model, and the batch backend can report an error
  state at all.
- Closing the window during a recording no longer leaves a websocket open, and running the tests
  no longer creates a folder in your home directory.

## 0.1.3

- **Dictations are no longer written into the app's own install folder.** Started from the start
  menu shortcut, mumblr wrote into the Velopack `current` directory, which the next update
  replaces wholesale - the file and its WAV would have been deleted by the first update that
  landed. A target inside the application directory now falls back to `Documents\mumblr`.
- A rejected transcription survives everything that happens afterwards. Copying, reverting or
  reloading the config mid-recording used to erase the error message, and the stop line then
  reported a clean stop over an empty buffer.
- A failing command warns instead of reporting in informational grey, and the "Recording resumed."
  message no longer overwrites it.
- The command log names the model that actually answered, read out of the CLI's own envelope,
  rather than the one the config asked for.
- The character count follows what you type, not only what mumblr writes.
- A prebuilt button and the hold key can no longer both start a command in the moment channel 1 is
  being paused - that could run two `claude -p` processes on one file.
- A typo in `keytermsEncoding` falls back to the encoding that works instead of the one that made
  every request fail.

## 0.1.2

- Release assets carry their version in the filename.
- The update check no longer claims to be the latest build when it never managed to ask.

## 0.1.1

- **Dictation works again.** 0.1.0 packed the keyterm list into a single value, which ElevenLabs
  read as one oversized keyterm and refused - every fresh install failed on its very first
  recording. Keyterms now go out as repeated parameters, and a term the API would reject is
  dropped instead of killing the request.
- A rejected request is no longer invisible: the stop message stopped overwriting the error that
  explained it.
- The status bar now shows the microphone, the STT backend's actual state, a key-present
  indicator, the character count and the running version.
- Prebuilt command buttons: the edits you dictate word for word every day are a click, with no
  microphone and no transcription round trip.
- A blank model or effort in the config can no longer downgrade a command; it falls back to Opus
  at high effort.

## 0.1.0

The first one.

- `mumblr .` creates `dictated-<timestamp>.md` in the folder you pass, with the WAV next to it
- Channel 1: dictation through ElevenLabs Scribe v2, realtime (default) or batch, `no_verbatim` on,
  auto language detection, user maintained keyterms and dictionary replacements
- Channel 2: hold the command key, speak an edit ("delete the last sentence", "clean this up"),
  and a local `claude -p` applies it to the file - with a command log, a snapshot and a revert hotkey
- Explicit microphone choice with a level meter; mumblr never follows the Windows default device
- Global hotkeys that work while your IDE has focus
