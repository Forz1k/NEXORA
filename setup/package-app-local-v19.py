"""Privately reproduce the self-contained x64 Windows Studio; never upload or execute it.

Consume the actual hosted native binaries and provenance, and publish the exact Git tree twice,
using the pinned SDK & official resolved Windows runtime packs. Record every output byte,
including any discrepancy from Windows CI (different build != hosted acceptance).
No attempt to construct an app-local package from an old physical ZIP or diagnostic snapshot.
"""
import argparse
import hashlib
import io
import json
import os
from pathlib import Path
import re
import runpy
import shutil
import stat
import subprocess as sp
import tarfile
import tempfile
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parent
GATE = runpy.run_path(str(ROOT / "verify-qa-git-provenance.py"))
MAN = runpy.run_path(str(ROOT / "native-pilot-bench/v18_app_local_manifest.py"))
PACKS = {
    "Microsoft.NETCore.App.Runtime.win-x64": ["LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT"],
    "Microsoft.WindowsDesktop.App.Runtime.win-x64": ["LICENSE"],
    "Microsoft.NETCore.App.Host.win-x64": ["LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT"],
}
REQUIRE = GATE["require"]


def sha(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def allowed_stable_sdk(config, found):
    """The validated hosted inventory must still match found exactly (not just feature band)."""
    declared = config.get("version")
    stable = re.compile(r"(?:0|[1-9][0-9]{0,2})\.(?:0|[1-9][0-9]{0,2})\.[1-9][0-9]{2}")
    if not isinstance(declared, str) or not isinstance(found, str) or not (
        stable.fullmatch(declared) and stable.fullmatch(found)
    ):
        return False
    if declared == found:
        return True
    if config.get("rollForward") != "latestPatch":
        return False
    want, have = (tuple(map(int, v.split("."))) for v in (declared, found))
    return want[:2] == have[:2] and want[2] // 100 == have[2] // 100 and want[2] <= have[2]


def assemble(repo, artifact, artifact_sha256, base, source, tested, output, sdk, packages, feed):
    exact = GATE["verify"](repo, artifact, artifact_sha256, base, source, tested)
    REQUIRE(not output.exists() and output.parent.is_dir(), "Output must be a fresh private directory")
    # The source tree used for the build contains only tracked files at the requested SHA.
    env = dict(os.environ, NUGET_PACKAGES=str(packages.resolve()), DOTNET_CLI_TELEMETRY_OPTOUT="1",
               DOTNET_NOLOGO="1", DOTNET_SKIP_FIRST_TIME_EXPERIENCE="1")
    env.pop("DOTNET_ROOT", None)
    if sdk.is_file():
        sdk = sdk.resolve()
    else:
        raise ValueError("An exact locally verified SDK executable is required")
    with tempfile.TemporaryDirectory(prefix="v19-private-", dir=output.parent) as tmp:
        tmp = Path(tmp).resolve()
        src = tmp / "src"
        src.mkdir()
        tracked = sp.check_output(["git", "-C", str(repo), "archive", "--format=tar", source])
        with tarfile.open(fileobj=io.BytesIO(tracked)) as archive:
            for entry in archive:
                REQUIRE(entry.isdir() or entry.isfile(), "Only tracked ordinary source files may enter this build")
                archive.extract(entry, src, filter="data")
        version = sp.check_output([sdk, "--version"], cwd=src, env=env, text=True).strip()
        config = json.loads((src/"global.json").read_text())["sdk"]
        REQUIRE(allowed_stable_sdk(config, version), "SDK must match the stable global.json policy")
        with ZipFile(artifact) as z:
            p = GATE["read_receipt"](z, "BUILD_PROVENANCE.json")
            proof = GATE["read_receipt"](z, "native-pilot-proof.json")
            h = GATE["read_receipt"](z, "native-v18-app-local-verdict.json")
            inventory = GATE["read_receipt"](z, "native-v19-app-local-inventory.json")
            REQUIRE(proof.get("compiledCommit") == source and proof.get("testedCommit") == tested and
                    proof.get("test") == "success" and proof.get("ownerHardware") is False,
                    "No successful hosted native proof for this build")
            REQUIRE(h.get("sourceCommit") == source and h.get("sourceTree") == exact["sourceTree"] and
                    h.get("status") == "WINDOWS_VM_QA_PASSED" and h.get("physicalAcceptance") is False and
                    inventory.get("sourceCommit") == source and inventory.get("sourceTree") == exact["sourceTree"] and
                    inventory.get("schema") == "nexora.app-local.inventory.v19" and inventory.get("dotnetSdk") == version and
                    inventory.get("manifestSha256") == h.get("manifestSha256") and inventory.get("physicalAcceptance") is False,
                    "Missing exact hosted app-local proof and inventory")
            binaries = {}
            for name, pin_name in [("native-runtime/nexora-host.exe", "hostSha256"),
                                   ("native-pilot/nexora_native_ffi.dll", "nativeSha256")]:
                key = "managed-wpf-probe/" + name
                rows = [r for r in p["files"] if r["path"] == key]
                leaf = z.getinfo("native-pilot-binaries/" + key)
                REQUIRE(len(rows) == 1 and rows[0]["sha256"] == proof[pin_name] and
                        rows[0]["bytes"] == leaf.file_size and 0 < leaf.file_size <= 16*1024**2,
                        "Native artifact or bounds disagree")
                target = tmp / Path(name).name
                target.write_bytes(z.read(leaf))
                REQUIRE(sha(target) == rows[0]["sha256"], "Native digest mismatch")
                binaries[pin_name] = target
        project = "src/Nexora.App/Nexora.App.csproj"
        # --source is restricted to the caller's cache of genuine signed NuGet pack archives.
        # Windows CI audits resolution separately. No third-party SDK, runtime or unsigned
        # substitute is downloaded or added by this recipe.
        log = tmp/"private-build.log"
        def run(*cmd):
            with log.open("ab") as out:
                sp.run([str(x) for x in cmd], cwd=src, env=env, stdout=out, stderr=sp.STDOUT, check=True, timeout=360)
        run(sdk, "restore", project, "-r", "win-x64", "-p:SelfContained=true", "--source", feed.resolve(), "-warnaserror")
        host, ffi = binaries["hostSha256"], binaries["nativeSha256"]
        args = [sdk, "publish", project, "-c", "Release", "--self-contained", "true", "-r", "win-x64",
                "-m:1", "-p:NexoraOwnedLabBuild=true", "--no-restore", "--disable-build-servers", "-warnaserror", "-p:DebugType=none",
                "-p:DebugSymbols=false", "-p:NexoraNativePilotFile="+str(ffi), "-p:NexoraNativePilotSha256="+sha(ffi),
                "-p:NexoraRuntimeHostFile="+str(host), "-p:NexoraRuntimeHostSha256="+sha(host),
                "-p:SourceRevisionId="+source]
        first, final, manifest = tmp/"first", tmp/"delivery"/"app-local", tmp/MAN["MANIFEST"]
        run(*args, "-o", first)
        deps = json.loads((first/"Nexora.deps.json").read_bytes())["libraries"]
        runtime = {k.split("/")[0].removeprefix("runtimepack."): k.split("/")[1]
                   for k in deps if k.startswith("runtimepack.")}
        REQUIRE(set(runtime) == set(PACKS)-{"Microsoft.NETCore.App.Host.win-x64"} and
                len(set(runtime.values())) == 1, "Unsupported runtime pack set")
        pack_version = next(iter(runtime.values()))
        REQUIRE(re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", pack_version), "Invalid SDK pack version")
        notices = first/"notices"
        notices.mkdir()
        pack_hashes = {}
        for pack, required_files in PACKS.items():
            name = pack.lower()
            package_dir = packages.resolve()/name/pack_version
            nupkg = package_dir/(name+"."+pack_version+".nupkg")
            REQUIRE(nupkg.is_file(), "Cannot establish exact runtime pack origin")
            # Verify the actual resolved NuGet signature; no trust exception/unsigned fallback.
            run(sdk, "nuget", "verify", "--all", nupkg)
            pack_hashes[pack] = sha(nupkg)
            dest = notices/(pack+"-"+pack_version)
            dest.mkdir()
            with ZipFile(nupkg) as z:
                legal = set(required_files) | {k for k in z.namelist()
                       if re.fullmatch(r"THIRD[ -]?PARTY[ -]?NOTICES(\.TXT)?", k, re.I)}
                for k in legal:
                    entry = z.getinfo(k)
                    REQUIRE(0 < entry.file_size <= 1024**2, "Unbounded runtime license")
                    (dest/k).write_bytes(z.read(entry))
        shutil.copyfile(src/"THIRD_PARTY_NOTICES.md",notices/"THIRD_PARTY_NOTICES.md")
        manifest.write_bytes(MAN["make"](first))
        run(*args, "-o", final, "-p:NexoraPortableRuntimeManifest="+str(manifest),
            "-p:NexoraPortableRuntimeSha256="+sha(manifest))
        shutil.copytree(notices,final/"notices")
        REQUIRE(MAN["make"](final) == manifest.read_bytes() == (final/MAN["MANIFEST"]).read_bytes(),
                "The privately built closure changed between passes")
        for assembly in ["Nexora.dll","Nexora.Core.dll"]:
            REQUIRE(source.encode() in (final/assembly).read_bytes(), "The source version is not embedded")
        rows = {p.relative_to(final).as_posix():sha(p) for p in sorted(final.rglob("*")) if p.is_file()}
        hosted = inventory["files"]
        delta = sorted(k for k in set(rows)|set(hosted) if rows.get(k) != hosted.get(k))
        REQUIRE(set(rows) == set(hosted), "Hosted/private package membership differs")
        # Managed PE/apphost/satellite/manifest may legitimately differ between compilers'
        # OS or checkout paths. Never substitute unverified runtime or publish other mismatches.
        permitted = MAN["LEGACY"] | {MAN["MANIFEST"], "en/Nexora.resources.dll","notices/THIRD_PARTY_NOTICES.md"}
        REQUIRE(set(delta) <= permitted, "Private/hosted runtime dependencies or native bytes differ: " + str(delta[:4]))
        record = {"schema":"nexora.app-local.private.v19","sourceCommit":source,"sourceTree":exact["sourceTree"],
                  "testedHostedCommit":tested,"manifestSha256":sha(final/MAN["MANIFEST"]),"files":rows,
                  "origin":"private Linux cross-publish, Windows x64, verified exact hosted native binaries",
                  "privateBuildSdk":version,"declaredSdk":config["version"],"sdkRollForward":config.get("rollForward"),
                  "runtimePackVersion":pack_version,"packSha256":pack_hashes,
                  "hostedArtifactSha256":artifact_sha256,"hostedInventoryDifferences":delta,
                  "equalsHostedAppLocalBytes":not delta,"privateCandidateExecution":"NOT_RUN",
                  "physicalAcceptance":False}
        delivery = final.parent
        (delivery/"APP_LOCAL_PROVENANCE.json").write_text(json.dumps(record,indent=2,sort_keys=True)+"\n")
        shutil.copyfile(log,delivery/"PRIVATE_BUILD.log")
        REQUIRE(not output.exists(), "Output appeared during build")
        delivery.rename(output)
        return len(rows), delta


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("repo","artifact","output","sdk","packages","feed"):
        parser.add_argument("--"+name, type=Path, required=True)
    for name in ("artifact-sha256","base","source","tested"):
        parser.add_argument("--"+name, required=True)
    count, delta = assemble(**vars(parser.parse_args()))
    print(json.dumps({"files":count,"hostedDifferences":delta,"physicalAcceptance":False}))
if __name__ == "__main__":
    main()
