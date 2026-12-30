---
id: 170-stt-languages-and-command-keyterms
track: main
---

# A picked language keeps the others allowed; spoken commands stop paying for 20 seconds

## Intent
Two things from the ElevenLabs changelog and pricing rules that touch mumblr. Realtime gained
`secondary_languages`, which the SDK describes as focusing language identification on a given set -
mumblr already has that set, the LANG picker list. And batch bills any request with more than 100
keyterms as at least 20 seconds, so a three-second spoken command carrying the whole keyterm list
cost like twenty.

## Acceptance
- [ ] With a language picked, Realtime sends the rest of the picker list as
      `secondary_languages`, as repeated parameters like keyterms. Auto sends none.
- [ ] The command clip sends at most the first 100 acceptable keyterms; dictation keeps the full
      list.
- [ ] The live realtime test proves the server echoes the secondary languages back.
- [ ] `dotnet build && dotnet test` green; README and `RELEASE_NOTES.md` say so.

## Decisions
- Michael: a picked language means "mostly this one", not "only this one" - an English sentence in
  a German take may come back English.
- Michael: auto stays open. The list ships as de/en in every `config.json`, so narrowing auto to it
  would hold anyone who never opened the file to two languages.
- The command clip keeps 100 terms rather than none: a command often names the very term it is
  about ("replace Aspire with ..."), and the head of the list is the user's priority.

## Out of scope
- `filter_background_audio`, `previous_text`, `transcript_edit`, raw PCM upload for batch.

## Log
- The server accepts `secondary_languages` with and without `language_code` and drops an unknown
  code silently instead of refusing the session - only the echo in `session_started` proves the
  list arrived, so that is what the live test asserts.
- A/B over clean TTS audio (German, an English sentence, German) gave identical, correct text with
  `language_code=de` alone, with `secondary_languages=en`, on auto, and on auto restricted to de/en.
  Scribe already code-switches on clean audio; any benefit shows on short or noisy takes, if at all.
  Release notes do not claim the old behaviour forced English into German.
- The first cut also narrowed auto to the whole list. Review pointed out the list is a shipped
  default, not a statement of what the user speaks; auto went back to sending nothing.
- Review suspected a keyterm of exactly 50 characters is refused by batch ("less than 50" in the
  API reference). Live: 49 and 50 characters both return 200; `KeytermPlanner` is right.
- Package bumps that went in alongside (Avalonia 12.1.4, CommunityToolkit.Mvvm 8.4.2, NAudio 3.1.0,
  MinVer 8) are a separate commit. NAudio 3.1 changed `WaveFormat` marshalling; review decompiled
  `WasapiCapture` as unchanged and found no call mumblr makes affected, but only a real recording on
  Windows proves the capture path - do one before the tag.
