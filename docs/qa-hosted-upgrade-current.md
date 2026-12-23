# Installed upgrade and rollback QA

Temporary private hosted Windows Server lab. Pin the 0.1.0 build from run 47706669923 and the current tested 1.0.0 build from run 48034427798 by source and independently recorded installer SHA-256. The GitHub Actions downloads are temporary; never substitute a different package after artifact expiry. Both are unsigned and not publishable.

Install 0.1.0, seed only synthetic settings, backup and one widget board, upgrade to 1.0.0, launch the newer binary against separate smoke data, uninstall, reinstall 0.1.0, launch it with its own separate smoke data, and uninstall. At each transition compare all three ordinary fixture files byte-for-byte and require the ordinary fixture tree to contain nothing else. Confirm the old executable hash after the rollback.

This is not a Windows 10 client upgrade, live use of a personal profile, proof of cross-version schema migration, an automatic rollback feature or permission to release.