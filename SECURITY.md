# Security

mumblr handles an ElevenLabs API key. It reads it from the `ELEVENLABS_API_KEY` environment
variable (or `XI_API_KEY`) and never from the config file, never from this repository, and never
writes it anywhere. The window says only when a key is missing.

## Reporting a vulnerability

Reach the author through the [GitHub profile](https://github.com/0xMMA) for anything that should not be
public first. For the rest an [issue](https://github.com/0xMMA/mumblr/issues) with the shape of the problem
is fine. No keys, no tokens and no dictated content in either.

Fixes go into the next release; older ones are not patched.

## By design

On standard ElevenLabs plans your audio is stored, not just processed. Do not dictate anything that
could not go into an external prompt.
