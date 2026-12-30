# Security

mumblr handles an ElevenLabs API key. It reads it from the `ELEVENLABS_API_KEY` environment
variable (or `XI_API_KEY`) and never from the config file, never from this repository, and never
writes it anywhere. The window says only when a key is missing.

## Reporting a vulnerability

[Report it privately](https://github.com/0xMMA/mumblr/security/advisories/new) on GitHub: only the
maintainer sees it until there is a fix. Say what somebody could do with it and how to reproduce it. No keys,
no tokens and no dictated content, not even there.

Anything that may be public from the start is an [issue](https://github.com/0xMMA/mumblr/issues).

Fixes go into the next release; older ones are not patched.

## By design

On standard ElevenLabs plans your audio is stored, not just processed. Do not dictate anything that
could not go into an external prompt.
