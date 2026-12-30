# Contributing

Thank you for looking into this. A bug report, an idea and a pull request are all welcome.

## Reporting a bug

Open an [issue](https://github.com/0xMMA/mumblr/issues) with what you did, what happened and what you
expected, and the version from the `...` menu. Leave out keys and anything from a dictation that should not
be public. For a vulnerability, read [SECURITY.md](SECURITY.md) first.

For something bigger than a fix, open an issue before you build it. mumblr is narrow on purpose, and
[the guide](docs/guide.md#what-it-deliberately-is-not) lists what it does not want to become.

## Building and testing

You need the .NET 10 SDK. The app runs on Windows; building and testing works on Linux too.

```
dotnet build
dotnet test
dotnet publish src/Mumblr.App/Mumblr.App.csproj -c Release -r win-x64 --self-contained -o publish
```

`dotnet test` never touches the network. The few tests that talk to ElevenLabs or run the real `claude` cost
money on every run and are armed separately:

```
MUMBLR_LIVE_TESTS=1 dotnet test --filter FullyQualifiedName~Live
```

They are there because the other tests can only assert what mumblr sends, not what comes back. You do not
need to run them for a pull request; say so if you changed a request or a shipped prompt.

| Project | What it holds |
|---|---|
| `src/Mumblr.Core` | State machine, speech-to-text backends, audio pipeline, config, skills, the calls to `claude` and `herdr`. Independent of the platform. |
| `src/Mumblr.App` | The Avalonia window, WASAPI capture, Windows hotkeys, updates through Velopack. |
| `test/Mumblr.Core.Tests` | Unit tests of the core |
| `test/Mumblr.App.Tests` | Headless tests of the view model and the real window |
| `tools/demo` | Makes the pictures and clips in `docs/assets`, without a display and without a call to ElevenLabs or Claude. Linux or WSL. |

## What a pull request needs

- A test for what changed, and a green `dotnet test`. CI runs it on Windows.
- A line in [CHANGELOG.md](CHANGELOG.md) if somebody who uses mumblr would notice, and the documentation if
  it says something else now. If the window looks different, `tools/demo/record.sh` makes the pictures again.
- English for code, comments, commits and everything in the window.

[AGENTS.md](AGENTS.md) goes further: the design rules of the window, how a release is made, and the traps
this repository has already fallen into. It is written for coding agents and just as useful to people.
