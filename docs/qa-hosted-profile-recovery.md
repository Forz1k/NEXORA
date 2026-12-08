# Installed profile recovery, hosted Windows

Two fresh synthetic fixtures open in the installed app on hosted Windows Server. A corrupt primary is initially left unchanged while the UI reads the working backup; an explicit app theme change writes a valid primary, keeps the damaged bytes and retains the original backup. A future schema is not downgraded: preview-only theme change leaves both files byte-identical and disabled transactional mode controls cannot apply, import, export or undo.

This does not touch the user's computer, shell, Windows setting, or existing profile. It is not proof of an OS restart, power-loss recovery, older-app compatibility with newer formats, or Windows 10 client acceptance.
