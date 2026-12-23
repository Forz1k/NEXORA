# Hosted render-endpoint QA

The existing WPF smoke uses an injected scalar and verifies opt-in, glow, decay, disable and reduced motion. This new check separately opens the actual default **render** meter in GitHub-hosted Windows, plays a generated two-second PCM tone at app-local volume, and requires a quiet/loud/quiet transition and meter cleanup. It does not record any samples from the output, use the microphone, change the output device or volume, or use a user's PC.

If this transient runner has no usable endpoint, or has a nonquiet baseline, the native path is explicitly unavailable/not quiet, not passed. A success is Windows Server hosted evidence, not client Windows 10, hardware support, real-game behavior or release acceptance. Windows 11 is deferred.
