---
id: 256-keyterm-library
track: main
---

# A long list of keyterms counts to the end

## Intent
Realtime takes 100 keyterms, and mumblr left out the rest without it being felt anywhere but in the text. Scribe v3
Live has a library beside them, for up to 10,000. One list stays one list: what is at the top is a keyterm, what is
below goes into the library.

## Acceptance
- [x] Realtime sends what does not fit among the keyterms as `keyterm_library`, with the first chunk.
- [x] Only to a model that is known to have one.
- [x] The settings say what happens to a list that is longer than the keyterms.
- [x] A live test with every limit at once.
- [x] "Claude" is among the keyterms of a fresh install.

## Decisions
- No switch and no second list. It costs nothing beside the keyterms, and there is nothing to decide.
- No lists per workspace. Michael starts mumblr from the taskbar, and with this size one list is enough for everything.
- A term that is refused as a keyterm is not put into the library, although that takes brackets and more than five
  words: Batch does not, and a list that depends on the mode is hard to explain.

## Log
- It is documented in the guide for keyterm prompting and not in the API reference. Tried instead: 10,001 terms, 51
  characters, an empty term, any chunk but the first and `scribe_v2_realtime` each end the session with
  `input_error`. Terms that are in both, or twice in the library, do not.
- Ten names out of Curse of Strahd, a synthetic voice, two runs each: without help "Wallachie", "Arginvostold", "Strahd
  von Sarowitsch". From the library "Vallaki", "Argynvostholt", "Strahd von Zarovich", also with 5000 other terms beside
  them. As keyterms the same and a little better ("Ireena" instead of "Irena"), so the order of the list still counts.
- English, two short texts, three runs each. Without help "Velapack" or "Velo Pak", "n-substitute", "Scriben", "test
  containers". As keyterms all right but for one "Test Containers" in three, from the library "N substitute" and "test
  containers" stayed in one of the texts. The other one is the table in the README, with the words as keyterms.
- "Claude" as a keyterm does not take anything away from "Cloud": the same text with and without, three runs each.
- `---`, `***`, `#`, an ellipsis and an emoji are taken in both places, so a list may have dividers in it.
- Review: an umlaut went out as six characters. Ten thousand long terms full of them were too much for the end of a
  short take at 2 Mbit/s. They go out as they are now.
- The first words came after 500 to 660 ms in all of them, with and without.
