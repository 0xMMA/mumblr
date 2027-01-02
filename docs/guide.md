# Guide

Everything the window does, in more detail than the [README](../README.md). What can be configured is in
[Settings](settings.md).

## The files

`mumblr .` creates `dictated-<timestamp>.md` in the current folder and opens a window. Next to it go:

- `dictated-<timestamp>.wav`, the audio of everything you recorded in this window
- `dictated-<timestamp>.raw.md`, what speech-to-text produced (after the dictionary pass) and nothing
  an LLM wrote
- `dictated-<timestamp>.missing.json`, when there is something to say about a recording: which part of its text is
  missing, so that it can be fetched later, that there were no words in it, or that you have marked it as done. It is
  also there while you are recording

Talk, press stop, record again, let Claude edit the result. The files stay on disk, where any Claude
Code session can read them by path. Started from the taskbar or the start menu there is no current
folder, and they go to `mumblr` in your documents. **Open folder** in the `...` menu takes you there.

The `.md` is what is on the page right now. It is empty until you have said something, and again after
the page has been cleared, which **To herdr** does as well. What you said is in the `.raw.md` either way.
If the page is empty when you close the window, the empty `.md` goes with it; the recording and the `.raw.md`
stay.

## The window

Narrow on purpose: it is meant to stand beside your terminal like a sidebar, and it opens where you
last closed it. A wider window gets more air, not more columns. From top to bottom it is the way the
text goes - your voice, the page, Claude - and the colour says who is writing: red is you, blue is
Claude, amber wants something from you.

**Copy** puts the whole text on your clipboard, with one short line in front that tells the reader it
was spoken: `Input from STT:`. An agent that knows this looks for the name you meant instead of
believing the one it was given. The **Dictation note** checkbox under the button switches the line
off, and the settings let you reword it. It goes with the text when it leaves the window
and is never in the file.

At the bottom:

- **The file name** opens the file in whatever your computer opens markdown with. What you change
  there is on the page when you come back to mumblr, and an undo in **Edits** takes it out again. If
  you went on in both, both are kept as long as they can be told apart; otherwise the page stays,
  mumblr says so, and undo has the other. An editor that still shows an older text and saves it takes
  the newer words off the page with it, and undo brings them back - so let it reload the file first.
- **Clear** empties the page for the next thought. Hold it until it has filled up - a click does
  nothing, and moving off it calls it off. It can be undone like any edit, and what you said stays in
  the `.raw.md`.
- **The pin** keeps the window in front of all others, so it can float over the terminal it is
  feeding. It is remembered for the next start.
- **The button beside it** goes to [Zen mode](#zen-mode).
- **`...`** has the [settings](settings.md), the folder with your files, the hotkeys and the updates.

<img src="assets/herdr.png" width="400" alt="The window with the pin at the bottom switched on, and To herdr next to Copy." />

### Into herdr

<picture>
  <source media="(prefers-reduced-motion: reduce)" srcset="assets/demo-herdr-still.webp">
  <img src="assets/demo-herdr.webp" alt="Somebody dictates two sentences and clicks To herdr while still recording: the text is in the terminal's input, the page is empty again, and Enter sends it" />
</picture>

<sub>The real window, staged. The terminal is a mock-up and not what herdr looks like.</sub>

If [herdr](https://herdr.dev) is installed on the same computer, there is a second button next to
Copy. **To herdr** puts what Copy would take into the pane you are looking at there, also when that
pane is on one of the machines you have connected over SSH. Pressed during a recording it stops the
recording first and waits for the last words: the button reads **Writing...** until they are there, and
**Sending...** from then on.

The text arrives as a paste and stays in the input, and the window herdr runs in comes to the front.
You read it over there and send it yourself, with Enter; mumblr presses that key only in
[Zen mode](#zen-mode), and only if you have asked for it. If you have gone to another window in the meantime, or begun something new here, you stay where you are. In a
terminal with several tabs the window comes to the front with the tab that was open last. What has
arrived is cleared from the page, so that the next dictation is a message of its own; **Undo** brings
it back. If you have added something while it was being sent, the page stays as it is. An agent that
is waiting for an answer gets nothing, because the text would be taken for the answer. A pane without
an agent in it gets the text as one line, so that no shell runs it line by line.

### Zen mode

<img src="assets/zen.png" width="320" alt="Zen mode: one row with the icon, Record and To herdr. During a recording it is red, and the icon shows what the microphone hears." />

For when you do not read your words over any more. The window becomes one row without a title bar, in front
of everything else: **Record**, **To herdr**, and nothing to distract you. During a recording all of it is red,
and the icon at the left moves with your voice. The bright button is the one that comes next.

It starts at the bottom right of the screen. Drag it by the icon or by any place that is not a button; it
comes back to where you left it, and mumblr opens as a row again if you closed it as one and no other mumblr
is running. The arrows at the right bring the whole window back, in its old place. To close it, right-click
mumblr in the taskbar. A second row goes above the first; rest the pointer on the icon to see which folder it
belongs to.

What went well is on the button and nowhere else. What did not is said in a card beside the row: a microphone
that is gone, a pane that is waiting for an answer, nothing to send yet. It also tells you when there is
text on the page already, because that goes along. What was sent is cleared from the page here too, and
**Edits** in the whole window has it.

**To herdr also presses Enter** is a switch in the settings, and it is off until you want it. Then the button
carries the sign for Enter, and one press during a recording stops it, waits for the last words and sends them
off. You do not see them first, and what a misheard word makes an agent do cannot be taken back. mumblr still
leaves Enter to you where it would be more than a message: in a pane without an agent, where a shell would run
the text, and when the agent has begun to ask you something, where Enter would be the answer. It knows that from
herdr, which does not recognise every dialog: a one-time notice of Claude Code can look like an agent that is
done. A recording that broke off is not sent at all.

If herdr is not installed, the second button is **Copy**. It ends the recording, copies the text and clears the
page, because in the row you would not see what is still on it. The hotkey for copying does the same there,
with herdr or without.

## Dictating

<img src="assets/recording.png" width="400" alt="The mumblr window while recording: the band with the record button is red, and the words still being recognised are tinted." />

Your speech becomes the text on the page. Two interchangeable backends, switchable in the window:

| Mode | What it does | Keyterms |
|---|---|---|
| **Realtime** (default) | Scribe v3 Live over a websocket. Text is written as you speak; words still being decided on are shown tinted in their place and are not part of the text yet. | 100, 1000 chars in all, and 10,000 more in a library it looks into when something sounds like them |
| **Batch** | Scribe v3, one POST when you stop. Slower to first text. | 1000, 50 chars each |

`no_verbatim` is on, so filler words and false starts are dropped inside the model. The language is
detected by default (**Any language**), which handles German with English technical terms out of the
box. When a short take in another language throws the detection off, the language picker sets the main
language for the next recording and for spoken commands. In Realtime the other languages in its list
stay allowed next to the one you picked; the settings have more to add. Client side there is a deterministic
dictionary pass with no LLM involved (`clod code` -> `Claude Code`).

### When the text does not come

Your credits are used up, the connection is gone, ElevenLabs has a bad day: what you say is in the audio file
before anybody transcribes it, so it is not lost. mumblr says so the moment it happens, and goes on recording. That
is also so when ElevenLabs cannot be reached at all - press Record and talk, the microphone does not wait for the
connection. In **Batch** nobody is asked before you stop, so that is when you hear of it.

The one thing that can come in between is the disk. If the audio file cannot be written, mumblr says that instead, and
what it has of the recording afterwards is the part that was written.

After the recording the notice has two buttons:

- **Transcribe again** sends that recording to ElevenLabs once more, with the Batch model, and puts the text in the
  place of whatever had arrived of it. If you have changed that part since, the text goes to the end of the page
  instead, and the card tells you to look for a part that is there twice. It is a step like any edit and can be undone. If it
  does not work yet, try again later.
- **Open folder** shows the audio file, to keep it or to have it transcribed somewhere else. A program that says the
  file is in use means this window: close it first, or press **Play** under **Recordings**, which opens a copy.

In Zen mode the notice stands beside the row, with the same buttons. Dismiss it and both are still in the `...` menu
of the whole window. Close the window, and the recording waits under **Recordings**.

### Recordings

**Recordings** in the `...` menu lists what was recorded in the folder of this window, newest first: when, how long, and
how it begins. What has no text yet, or not all of it, is marked in amber and has **Transcribe again** beside it. That
works for as long as the audio file is there, also next month, when there are credits again. When you open a window in a
folder where something is missing, mumblr says so once.

The text goes into the `.raw.md` of that recording, behind what is there already. Only the recording of the window you
are in goes onto its page, in its place. Click a recording to **Play** it, to **Copy** what was said, or to **Put** it
**on the page**, at the end of what you have there.

A recording from before mumblr 0.5.1 has no note of what is missing. It is listed as without text when it has none,
which may just mean that nothing was said. **Mark as done** takes the amber off, and you can still transcribe it
later. So does transcribing it, if nothing is heard.

If mumblr or the computer crashes in the middle of a recording, nobody knows how much of the text had arrived, so all of
that recording is offered again. What was there already is then in the `.raw.md` twice.

What another mumblr window has open is in the list but cannot be touched from here. mumblr only knows about windows on
the same computer: in a folder that is synced, leave a recording alone that is running on another one.

### Cleaning up

Nothing goes away by itself, and ten minutes of audio are 19 MB. Under **Recordings**, **Delete** gets rid of the one you
have clicked. **Clean up** does it with more at once, in this folder:

- **Older than a week** is everything nothing was recorded into or written on for that long. A recording whose text is
  missing stays, unless you have marked it as done: it may be all there is of what you said.
- **Everything** takes those along, and says how many they are.

Audio, text and page of a recording go together, and so do empty files from windows nobody said anything in. Three
things stay: what is open in a window, a page you only typed on, because it is not in the list, and every file that is not
mumblr's own. A page you typed on stays as well when nothing was heard in the audio beside it. What another program is
playing is left alone, all of it.

It all goes to the recycle bin, and you can get it back from there. If that does not work, because the folder is on a
network drive, the recycle bin is switched off or it is more than there is room for, mumblr says so and deletes nothing.
**Open folder** takes you to where you can do it yourself.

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
change and the way back to your original dictation, exactly as it was transcribed. If an edit fails or
is cancelled, your words are back in the field to run again.

An undo takes back the edit, not what you dictated after it. If you spoke into the middle of what
Claude had written, there is no such place any more, and those words go to the end. What you typed in
there goes with the edit, and Ctrl+Z brings it back. mumblr says so in both cases. The original is
kept in the `.raw.md` file, which is read-only on disk between appends, so an edit cannot reach it
even though Claude has edit rights in the folder.

Claude is told that the dictation is a speech-to-text transcript. Within the part a command changes, a
misheard word is put back where the context makes clear what you said; two spellings of a name stay
when they could be two people, and nothing outside that part is touched. That comes from the shipped
header prompt (`claude.headerPrompt`) - an edited one keeps whatever you wrote.

### Skills behind the slash

<img src="assets/edited.png" width="400" alt="The window after /prompt: the text is a structured prompt, and a card says what changed and offers an undo." />

Type `/` and the menu lists what your own Claude Code offers: your skills and commands in `~/.claude`,
then those of the plugins you have enabled. Type on to narrow it down, arrows to choose, Enter to run,
Tab to complete the name and add something first - `/humanizer keep the last paragraph`. mumblr brings
two of its own, always on top:

- **/grammar** fixes grammar, sentence structure and word order and changes nothing else: not the
  content, and not its language. German dictation with English terms comes back as German dictation
  with English terms.
- **/prompt** is the "get a prompt" in the tagline. It shapes the dictation into something you can
  hand to a coding agent - the ask first, then the context you gave, then the constraints - and ends
  with an *Open questions* section holding every gap and contradiction as a question. It adds nothing
  you did not say: a shaping that fills the gaps for you would be inventing requirements about a
  codebase it has never seen.

To reword one, write a skill or a command of the same name (`~/.claude/commands/grammar.md`); it takes
the shipped one's place. Any other markdown file in that folder is a command of your own.

A skill is handed to Claude as text, for this one file: Claude Code's hooks, output styles and
`CLAUDE.md` stay out of it, because a hook that formats edited files would format your dictation. A
skill that wants to run commands or write other files is told to do the part about the text and leave
out the rest. Skills inside the repository you are dictating in are not offered, and there is no
switch for that: they would let a repo you cloned run its own instructions over what you say.

## In the terminal

`mumblr --help` says what there is. Besides the folder for the window, the two lists under **Settings**, **Words** can be
kept from there:

```
mumblr keyterms                                list them
mumblr keyterms add "Vallaki" "Argynvostholt"  add some; --top puts them before all others
mumblr keyterms remove "Vallaki"               take some out
mumblr replacements                            the same for replacements
mumblr replacements add "Wallachie" "Vallaki"
mumblr replacements remove "Wallachie"
```

No window opens for it. One that is open follows by itself, and a change counts from the next recording on. The exit
code is 0 when everything was done, 1 when something was not, and 2 when the command makes no sense. A folder with the name of a command
is `mumblr .\keyterms`.

### Let your agent keep the list

Whoever gets your dictation is the first to notice that a name is wrong again. Tell it in the `CLAUDE.md` of the project
what to do about it, or in the file your agent reads:

```markdown
Text that begins with "Input from STT:" was dictated, and names in it may have been misheard. If a name from this
project comes out wrong more than once, run `mumblr keyterms add "<the right spelling>"`. See `mumblr --help`.
```

Claude Code asks before it runs a command. To let it do this one by itself, add it to the `permissions` in the
`.claude/settings.json` of the project, for both shells it may use on Windows:

```json
{ "permissions": { "allow": ["Bash(mumblr keyterms add *)", "PowerShell(mumblr keyterms add *)"] } }
```

It has to run on the computer mumblr is installed on. An agent at the other end of an SSH connection does not get at the
list; let it tell you the names, and paste them into the settings.

## States

Exactly one writer at a time:

| State | Editor | Writer |
|---|---|---|
| **Idle** | free | you |
| **Recording** | locked | STT, appending at the marker set when recording started |
| **Commanding** | locked | `claude -p`, buffer reloaded from disk afterwards |

Starting a command while recording pauses the recording and resumes it when the command is done.

While recording, the window title says so and the taskbar button flashes whenever mumblr is not the
window in front. A recording forgotten behind the IDE keeps the microphone open and the meter running;
the flash is for the one state only you can end.

## What it deliberately is not

- No wake word and no hands-free control - you press something to record.
- No faked keystrokes into other applications. The output is a file, the clipboard, and with herdr a
  paste, which waits for your Enter unless you have switched that off for Zen mode.
- No diarization and no long recordings. It is built for a few minutes of thinking out loud.
- No prompt library. What Claude Code already has behind its `/` is behind this one too.
- No cloud LLM inside the app. The only model that touches your text is the Claude Code you installed
  yourself.
- No editing while a recording runs - one writer at a time, by design. See [States](#states).
