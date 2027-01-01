---
id: 255-mixed-languages
track: main
---

# Follow a language that changes in the middle of a sentence

## Intent
Michael mixes German and English in one sentence. Scribe v3 Live has `multilang_mode=true` for that.

## Acceptance
- [ ] Settled with Michael first: whether it is wanted at all, after what is measured below.
- [ ] A recording of a real voice that comes out better with it than with German picked.
- [ ] If so: a switch in the settings, off as shipped, and sent to `scribe_v3_live` only.

## Decisions
- Waiting, because the measurement speaks against it. Picking German in the window does what was hoped for.

## Measured (2027-01-01, realtime, `scribe_v3_live`, vad 0.8 s, four keyterms)
- The server takes it with and without `language_code`, `secondary_languages` and keyterms. `session_started` does
  not echo it. `scribe_v2_realtime` refuses the session with `invalid_request`.
- Three mixed texts of 20 seconds, three synthetic voices. Two came out complete and nearly word for word the same in
  every setting, 5 runs each. In the third a whole clause was gone without a sign ("because the integration tests are
  timing out again"):

  | | clause missing |
  |---|---|
  | any language | 4 of 7 |
  | any language, `multilang_mode` | 7 of 7 |
  | `de` with `en` as secondary | 0 of 7 |
  | `de`, `multilang_mode` | 0 of 7 |

- The same text with noise under it: complete in all 24 runs. Five short phrases in both languages: the same everywhere,
  one run each.
- So nothing came out better with it. Synthetic voices, and one text that shows a difference: a hint, not a proof.
