# NEXORA
NEXORA is a local-first Windows 10 22H2 x64 desktop personalization application. This repository is private; no public distribution is authorized. Foundation (0.1) is in development.

## Foundation
The WPF desktop shell is the control surface; the portable .NET core manages application settings and recovery. No wallpaper, widget or system module is represented as available until it actually works. Setup and the desktop shell run as the signed-in user, not as administrator.

## From source
Install the .NET 10 SDK. On a Windows 10 22H2 x64 development machine:
```powershell
dotnet build src/Nexora.App/Nexora.App.csproj -c Release
dotnet run --project src/Nexora.App/Nexora.App.csproj
```
To start without applying saved appearance or changing startup registration, launch `Nexora.exe --safe-mode`. The current desktop map represents monitor geometry; it does not read or publish desktop content.
See [Testing](TESTING.md) for private installer output, clean-machine acceptance, and the difference between cross-build and Windows execution.

[Roadmap](ROADMAP.md) · [Architecture](ARCHITECTURE.md) · [Design system](DESIGN_SYSTEM.md) · [Progress](IMPLEMENTATION_PROGRESS.md) · [Security](SECURITY.md) · [Third-party register](THIRD_PARTY_NOTICES.md)

