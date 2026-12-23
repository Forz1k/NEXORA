# Hosted post-save process interruption

The installed application writes a disposable synthetic setting through its Appearance page and publishes a ready marker after persistence. The disposable CI job confirms marker PID and executable path, force-stops only the process it started, and verifies a fresh instance reloads the committed setting while preserving the previous backup byte-for-byte. The second instance rejects unexpected fixture files.

This simulates an abrupt process loss **after a committed save**; it does not simulate power loss, interrupt a file replacement halfway through, change Windows settings, start any code on an owner's PC, or establish Windows 10 client acceptance.
