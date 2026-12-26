# Offline QR dependency provenance

- Package: Net.Codecrete.QrCodeGenerator, exact NuGet version 3.2.1 (no floating range).
- Upstream: https://github.com/manuelbl/QrCodeGenerator
- Publisher source commit in the actual official package nuspec: 6d9546ee4c8fd514e9aa4a5a65ea7133ab9c19e4.
- Official package: https://www.nuget.org/packages/Net.Codecrete.QrCodeGenerator/3.2.1
- Official bytes: https://api.nuget.org/v3-flatcontainer/net.codecrete.qrcodegenerator/3.2.1/net.codecrete.qrcodegenerator.3.2.1.nupkg
- NuGet nupkg SHA-256: 2a3c3ee507e10ecdb8832948139482f9af35523990368f70d6f35b13044359cc.
- NuGet content hash (SHA-512): MLseDo4x2T8+7gbXDt5vLjC4b6v4SavtrwoM+adKjlicnTHAqII4zAWy8VL5D94oB3VA8qz7bvMyOxfVLJnARg==
- `dotnet nuget verify --all` verified the NuGet.org repository signature. This is not a NEXORA Authenticode/publisher signature.
- Actual package declares net6.0 and .NETStandard2.0 groups with zero dependencies. .NET 10 selects net6.0 QrCodeGenerator.dll (177,152 bytes; SHA-256 4953d4f09d97d83afc9042158a6fcf31ed74f934228af937da492f64de4c58ce).
- License: MIT. Exact source license: https://github.com/manuelbl/QrCodeGenerator/blob/6d9546ee4c8fd514e9aa4a5a65ea7133ab9c19e4/LICENSE ; Git blob 35b9a8b0e8166515fb16c7dbcc37925f688ee6ad, SHA-256 0b779e4665125a151b77b93a636bfec5ceb2c9ce656408f46a4f312e80745c35. Full notice wording preserved as QR_LICENSE.txt (only trailing blank line normalized; shipped SHA-256 6feb075a6d17c04946ae04db54b09762ff26ff4f9e316187c658fbc4c56f8fd7); copied to compiled and publish output. Preserve it in distributed archives. The upstream project began as a C# port of Project Nayuki's Java QR library and is now maintained by Manuel Bleichenbacher.
- Framework-dependent packages.lock.json, win-x64 packages.win-x64.lock.json, and win-x64 single-file packages.win-x64.single.lock.json contain the exact same QR version/hash. The single-file lock also records Microsoft.NET.ILLink.Tasks 10.0.15, the SDK 10.0.404 implicit build-time package used by the existing single-file publish option (not a new QR runtime dependency). Project restores locked. Use normal `dotnet build`, `dotnet publish -r win-x64 --self-contained true`, or existing single-file publish with `-p:PublishSingleFile=true`; for an explicit locked win-x64 restore specify `-p:RuntimeIdentifier=win-x64 -p:SelfContained=true --locked-mode`, adding `-p:PublishSingleFile=true` when needed (not `dotnet restore -r`, which uses RuntimeIdentifiers and may include host RID). An SDK version changing its implicit build dependency requires an explicitly reviewed lock update, not disabling the lock.
- Runtime code uses only QrCode.EncodeText/Ecc.Medium/Size/GetModule. No QR-generating web service, arbitrary content support, persistent outputs, extra graphic/font/image packages or terminal setting changes. No runtime network access by the QR generator.

Independent verification uses an already available Linux libzbar (not a NEXORA runtime dependency, not vendored in the package). It decodes a raster of the actual console QR; test-only Python creates the raster from terminal cells. This is not a phone camera or physical Windows test.
