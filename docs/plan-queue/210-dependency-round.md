---
id: 210-dependency-round
track: main
---

# Bring NAudio and the GitHub Actions up to date

## Intent
What is left over once Velopack (180) and xunit (190) have their own tasks. As of 2026-12-30: NAudio
3.1.0 -> 3.4.0 (`NAudio.Core` and `NAudio.Wasapi`, always the same version), `actions/checkout` v4 ->
v7, `actions/setup-dotnet` v4 -> v6, `actions/upload-artifact` v4 -> v7. The actions are three and two
majors behind, and an old major stops working when GitHub retires the Node version it runs on.

## Acceptance
- [ ] The NAudio release notes between 3.1.0 and the version taken are read for changes to
      `WasapiCapture`, `WaveFormat` and device enumeration.
- [ ] Both NAudio packages move together, and a real take on Windows records, stops, and leaves a WAV
      that plays. The test suite fakes the capture and proves nothing here.
- [ ] The release notes of each action are read for breaking changes; both workflows are green on a
      branch before `main`.
- [ ] `fetch-depth: 0` still gives MinVer its tags: the version in the build log is not
      `0.0.0-alpha.0`.
- [ ] A beta tag runs `release.yml` to the end, including the upload.

## Out of scope
- Velopack and `vpk` (180), xunit and the test SDK (190).
- AvaloniaEdit, which stays at 12.0.0 (see the traps in `AGENTS.md`).
