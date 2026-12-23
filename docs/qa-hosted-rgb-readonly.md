# Installed read-only RGB QA

The hosted Windows test owns a local-only mock SDK listener. It requires no device, actual OpenRGB installation, outbound traffic, colour changes, or personal PC. Palette controls and navigation do not contact the listener. The explicit inventory action must send exactly version, count and one indexed description request, show the synthetic device, and close. A second pending request must cancel and clear when leaving; returning must not reconnect automatically. Unexpected commands fail the test.

This is not physical RGB compatibility, hardware control, or host Windows 10 acceptance.