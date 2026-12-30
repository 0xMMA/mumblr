---
id: 190-xunit-4-testing-platform
track: main
---

# Move the test projects to xunit.v3 4 and Microsoft.Testing.Platform

## Intent
xunit.v3 4.0 dropped MTP v1 and brings `Microsoft.Testing.Platform.MSBuild` 2.x, whose targets make
`dotnet test` on the .NET 10 SDK refuse the VSTest path outright ("Testing with VSTest target is no
longer supported by Microsoft.Testing.Platform on .NET 10 SDK and later"). Staying on 3.2.2 / 17.14.1 works today; the
move is a change of how tests are run, not a version bump, so it gets its own commit.

## Acceptance
- [ ] `global.json` opts `dotnet test` into Microsoft.Testing.Platform, or the test projects use
      `xunit.v3.mtp-off` to stay on VSTest - whichever keeps the commands in `AGENTS.md` short.
- [ ] The `[AvaloniaFact]` tests (MainWindowTests, WindowLayoutTests, MainViewModelTests) actually
      run, not merely compile: the Avalonia.Headless.XUnit in use was built against
      `xunit.v3.extensibility.core` 3.2.2, and xunit.v3 4 pins 4.0.2. If they do not, this task
      waits for an Avalonia.Headless.XUnit built against xunit 4.
- [ ] The live-test filters in `AGENTS.md` (`FullyQualifiedName~Live`, `~LiveElevenLabs`,
      `~LiveClaude`) are rewritten in the syntax that actually selects those tests, and each is run
      once to prove it selects the right ones and still skips without `MUMBLR_LIVE_TESTS=1`.
- [ ] CI and the release workflow run the tests and fail on a failing test.
- [ ] `dotnet build && dotnet test` green on Linux and on `windows-latest`.

## Out of scope
- Fixing the existing xUnit1051 analyzer warnings, unless the new version turns them into errors.
