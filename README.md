<h1><img src="src/Mumblr.App/Assets/mumblr.png" height="44" align="absmiddle" alt="" /> mumblr</h1>

[![CI](https://img.shields.io/github/actions/workflow/status/0xMMA/mumblr/ci.yml?branch=main&label=ci)](https://github.com/0xMMA/mumblr/actions/workflows/ci.yml)
[![Latest release](https://img.shields.io/github/v/release/0xMMA/mumblr)](https://github.com/0xMMA/mumblr/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/0xMMA/mumblr/total)](https://github.com/0xMMA/mumblr/releases)
[![License: MIT + Commons Clause](https://img.shields.io/badge/license-MIT%20%2B%20Commons%20Clause-blue.svg)](LICENSE)

**Think out loud, get a prompt.**

mumblr writes down what you say, as markdown in the folder you start it from, and lets your own Claude
Code edit it. Copy it from there, or send it directly to your [herdr](https://herdr.dev). A narrow window
that stands beside your terminal, or one row in front of it. Free for Windows (x64).

<picture>
  <source media="(prefers-reduced-motion: reduce)" srcset="docs/assets/demo-still.webp">
  <img src="docs/assets/demo.webp" alt="mumblr beside a terminal: somebody dictates a few loose sentences about a checkout, runs /prompt, gets them back as a prompt with constraints and open questions, copies it and pastes it into a coding agent" />
</picture>

<sub>The real window and what Claude really answered, staged and sped up. The terminal is a mock-up.</sub>

<details>
<summary><b>If you use herdr: one click instead of copy and paste</b></summary>
<br>

<picture>
  <source media="(prefers-reduced-motion: reduce)" srcset="docs/assets/demo-herdr-still.webp">
  <img src="docs/assets/demo-herdr.webp" alt="Somebody dictates two sentences and clicks To herdr while still recording: the text is in the terminal's input, the page is empty again, and Enter sends it" />
</picture>

<sub>The real window, staged. The terminal is a mock-up and not what herdr looks like. The button is only there
if herdr is installed.</sub>

</details>

<details>
<summary><b>If your terminal has the whole screen: Zen mode</b></summary>
<br>

<picture>
  <source media="(prefers-reduced-motion: reduce)" srcset="docs/assets/demo-zen-still.webp">
  <img src="docs/assets/demo-zen.webp" alt="mumblr in front of a terminal that fills the screen. One click makes it a single row in the corner. Somebody presses Record there, says two sentences and clicks To herdr: the text is in the terminal and has been sent" />
</picture>

<sub>The real window, staged; the terminal is a mock-up. Pressing Enter is off until you switch it on in the
settings.</sub>

</details>

## What it does

- **Dictate.** Press Record and talk. The text appears while you speak, and German with English technical
  terms in it is no problem. Stop, think, record again: it goes on where you were.
- **Edit in your own words.** Type or say what should change - *delete the last sentence*, *shorter* - and
  the Claude Code on your computer does it. One click takes it back.
- **Get a prompt.** `/prompt` turns thinking out loud into something a coding agent can work with, and lists
  what you left open as questions. `/` also offers your own Claude Code skills and commands.
- **Hand it over.** **Copy** puts one short line in front, so the agent knows that it was spoken. If you use
  herdr, one click on **To herdr** ends the recording, puts the text into the pane you are looking at, also on
  a machine over SSH, and takes you there. Enter is the only key you press ([more](docs/guide.md#into-herdr)).
- **Keep it at hand.** The pin holds the window in front of all others. [Zen mode](docs/guide.md#zen-mode) makes
  it one row with the two buttons you need, and if you like, that one click sends your words off, too.

## Teach it your words

Speech-to-text has never heard of your project. Write down the names and terms you say, and mumblr has ElevenLabs
listen for them: libraries, products, colleagues, the villains of your campaign.

| You say | Without the list | With it |
|---|---|---|
| Velopack | Velapack | **Velopack** |
| NSubstitute | n-substitute | **NSubstitute** |
| Scriban | Scriben | **Scriban** |

<sub>One short text, read by a synthetic voice, three times with the list and three times without.</sub>

It is one list, under **Settings**, **Words** in the `...` menu, one term per line, and you can paste one you have
somewhere else. The few that are in it from the start are examples; take out what you do not say. What you say most
goes to the top. For what still comes out wrong there are replacements right below it
([more](docs/settings.md#the-window)).

Your agent can do it for you: it is the first to notice that a name is wrong again, and `mumblr keyterms add "Scriban"`
is all it needs to know ([what to tell it](docs/guide.md#let-your-agent-keep-the-list)).

There is room for more than 10,000 terms, and a long list costs no more than a short one. That goes for Realtime, which
is what mumblr starts with. Batch takes the first 1,000 and is
[billed differently](docs/settings.md#the-settings-file).

## Install

You need an [ElevenLabs](https://elevenlabs.io) key, which is billed per minute of audio, and
[Claude Code](https://claude.com/claude-code) on your `PATH` if you want the edits.

1. Set your key in a terminal: `setx ELEVENLABS_API_KEY "your-key"`
2. Download `Setup.exe` from the [latest release](https://github.com/0xMMA/mumblr/releases/latest) and run it.
   It is not signed, so Windows may ask whether you trust it. (`Portable.zip` runs from wherever you unzip it;
   put `current\bin` in there on your `PATH` yourself.)
3. Open a **new** terminal, go to the repository you are working in, and start it with `mumblr .`
4. Pick your microphone at the top of the window, and press **Record**.
5. Give it [your words](#teach-it-your-words): `...`, **Settings**, **Words**. It is a minute's work and counts for
   every recording after it.

## Privacy

Your voice and your list of words go to ElevenLabs, which **stores** audio on its standard plans. Do not dictate
anything that must not leave your computer, and do not put it on the list: no credentials, no customer names.
Edits run through the Claude Code you installed and signed in to. **To herdr** hands the text to the herdr on
your computer, which takes it to the machine you are connected to there. Besides ElevenLabs, mumblr itself only
contacts GitHub, to check for updates. No telemetry.

## Documentation

- [Guide](docs/guide.md): the window, Zen mode, dictating, editing, skills, herdr, and what mumblr deliberately is not
- [Settings](docs/settings.md): keyterms, dictionary, models, hotkeys, updates and pre-releases
- [Changelog](CHANGELOG.md)

## Contributing

Contributions are welcome: open an [issue](https://github.com/0xMMA/mumblr/issues) or a pull request.
[CONTRIBUTING.md](CONTRIBUTING.md) says how to build and test it, and what a change needs.

## Security

Please read [SECURITY.md](SECURITY.md) before you report a vulnerability.

## License

MIT + Commons Clause, see [LICENSE](LICENSE): use it, change it, share it, but do not sell it.

The text is set in [iA Writer Quattro](https://github.com/iaolo/iA-Fonts), everything around it in
[IBM Plex Sans](https://github.com/IBM/plex), both under the SIL Open Font License; the licences are in the
`licenses` folder beside the app.

<sub>mumblr is an independent project and is not affiliated with or endorsed by Anthropic, ElevenLabs or
herdr.</sub>
