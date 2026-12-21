"""Read-only preflight for a GitHub-hosted Windows PR artifact used in physical QA."""

import argparse
import hashlib
import json
import os
import re
import stat
import subprocess
import sys
from pathlib import Path
from zipfile import BadZipFile, ZipFile

OID = re.compile(r"[a-f0-9]{40}")
DIGEST = re.compile(r"[a-f0-9]{64}")
IDENTITY = "source-identity.json"
PROVENANCE = "BUILD_PROVENANCE.json"
MAX_ARTIFACT_BYTES = 768 * 1024**2
MAX_RECEIPT_BYTES = 2 * 1024**2


class InvalidEvidence(ValueError):
    """The supplied inputs do not establish the claimed build identity."""


def require(condition, reason):
    if not condition:
        raise InvalidEvidence(reason)


def unique_fields(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result, "Duplicate JSON receipt field")
        result[key] = value
    return result


def read_receipt(archive, name):
    members = [member for member in archive.infolist() if member.filename == name]
    require(len(members) == 1, f"Expected one root receipt: {name}")
    member = members[0]
    require(0 < member.file_size <= MAX_RECEIPT_BYTES and not member.is_dir(),
            f"Invalid receipt size: {name}")
    with archive.open(member) as stream:
        data = stream.read(MAX_RECEIPT_BYTES + 1)
    require(len(data) == member.file_size, f"Invalid receipt bytes: {name}")
    try:
        result = json.loads(data.decode("utf-8-sig"), object_pairs_hook=unique_fields)
    except (UnicodeError, json.JSONDecodeError) as error:
        raise InvalidEvidence(f"Cannot decode receipt: {name}") from error
    require(isinstance(result, dict), f"Invalid receipt object: {name}")
    return result


def git(repo, *args, acceptable=(0,)):
    # Use immutable local objects, not replace refs, the environment's index, or
    # implicit network fetches from a partial clone. Missing objects fail closed.
    env = {key: value for key, value in os.environ.items() if not key.startswith("GIT_")}
    env["GIT_NO_LAZY_FETCH"] = "1"
    env["GIT_ALLOW_PROTOCOL"] = ""  # Also fail closed on Git without GIT_NO_LAZY_FETCH.
    env["GIT_TERMINAL_PROMPT"] = "0"
    command = ["git", "--no-replace-objects", "-C", str(repo), *args]
    result = subprocess.run(command, env=env, capture_output=True, timeout=15, check=False)
    require(result.returncode in acceptable, "Cannot verify local Git objects; obtain the exact commits first")
    return result.returncode, result.stdout.decode("ascii").strip()


def commit_object(repo, oid):
    require(git(repo, "cat-file", "-t", oid)[1] == "commit", "Source reference is not an immutable commit")
    fields = git(repo, "show", "-s", "--format=%H %T %P", oid)[1].split()
    require(len(fields) >= 2 and fields[0] == oid and all(OID.fullmatch(x) for x in fields),
            "Malformed local Git commit record")
    return fields[1], fields[2:]


def digest_exact(stream, expected_bytes):
    stream.seek(0)
    digest = hashlib.sha256()
    remaining = expected_bytes
    while remaining:
        data = stream.read(min(remaining, 1024**2))
        require(bool(data), "Hosted artifact length changed during preflight")
        digest.update(data)
        remaining -= len(data)
    require(not stream.read(1), "Hosted artifact length changed during preflight")
    return digest.hexdigest()


def verify(repo, artifact, artifact_sha256, base, source, tested, require_stacked=False):
    require(all(OID.fullmatch(x) for x in (base, source, tested)) and len({base, source, tested}) == 3,
            "Expected three distinct, full Git commit IDs (PR base, head, tested merge)")
    require(DIGEST.fullmatch(artifact_sha256), "Expected a full independent artifact SHA-256")
    with artifact.open("rb") as stream:
        info = os.fstat(stream.fileno())
        require(stat.S_ISREG(info.st_mode) and 0 < info.st_size <= MAX_ARTIFACT_BYTES,
                "Expected a bounded ordinary hosted artifact file")
        require(digest_exact(stream, info.st_size) == artifact_sha256,
                "Hosted artifact SHA-256 disagrees with the independent receipt")
        stream.seek(0)
        with ZipFile(stream) as archive:
            require(len(archive.infolist()) == len(set(archive.namelist())), "Duplicate artifact path")
            receipt = read_receipt(archive, IDENTITY)
            provenance = read_receipt(archive, PROVENANCE)
        require(digest_exact(stream, info.st_size) == artifact_sha256,
                "Hosted artifact changed during preflight")

    require(receipt == provenance.get("source"), "Artifact source receipts disagree")
    require(type(receipt.get("schemaVersion")) is int and receipt["schemaVersion"] == 2 and
            receipt.get("sourceRelationship") == "pr-merge-second-parent" and
            receipt.get("environment") == "github-hosted-windows" and
            receipt.get("physicalAcceptance") is False and provenance.get("physicalAcceptance") is False,
            "Required hosted Windows PR-merge provenance is missing")
    require(receipt.get("sourceCommit") == source and receipt.get("testedCommit") == tested,
            "Artifact source or tested commit differs from the independently pinned commits")
    require(receipt.get("sourceTreeVerifiedByCheckout") is True and receipt.get("treesEquivalent") is True,
            "Artifact has not asserted exact checkout-tree equivalence")

    base_tree, _ = commit_object(repo, base)
    source_tree, _ = commit_object(repo, source)
    tested_tree, parents = commit_object(repo, tested)
    require(parents == [base, source], "Actual tested PR merge does not have the pinned base/head parents in order")
    require(source_tree == tested_tree == receipt.get("sourceTree") == receipt.get("testedTree"),
            "Local source tree, tested merge tree and hosted receipts are not identical")
    require(git(repo, "rev-parse", "--is-shallow-repository")[1] == "false",
            "Ancestry evidence requires non-shallow local history")
    ancestor = git(repo, "merge-base", "--is-ancestor", base, source, acceptable=(0, 1))[0] == 0
    merge_base = git(repo, "merge-base", base, source)[1]
    require(OID.fullmatch(merge_base), "Stack merge base could not be verified")
    require(not require_stacked or ancestor, "Pinned base is not in the PR head ancestry")
    return {
        "schema": "nexora.qa.git-provenance.v1",
        "status": "EXACT_HOSTED_TREE_VERIFIED",
        "sourceCommit": source,
        "testedCommit": tested,
        "sourceTree": source_tree,
        "testedTree": tested_tree,
        "baseCommit": base,
        "baseTree": base_tree,
        "mergeBaseCommit": merge_base,
        "baseIsAncestorOfHead": ancestor,
        "testedParents": parents,
        "artifactSha256": artifact_sha256,
        "artifactBytes": info.st_size,
        "physicalAcceptance": False,
        "binaryStarted": False,
    }


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo", required=True, type=Path, help="Trusted local Git checkout with the three full objects")
    parser.add_argument("--artifact", required=True, type=Path)
    parser.add_argument("--artifact-sha256", required=True, help="Independent digest from the authenticated Actions record")
    parser.add_argument("--base", required=True, help="Verified feature base for the tested merge, not a stale PR snapshot")
    parser.add_argument("--source", required=True, help="Exact PR head")
    parser.add_argument("--tested", required=True, help="Exact tested GitHub PR merge commit")
    parser.add_argument("--require-stacked", action="store_true", help="Also require the pinned base in the PR head ancestry")
    args = parser.parse_args(argv)
    try:
        evidence = verify(**vars(args))
    except (InvalidEvidence, BadZipFile, OSError, subprocess.SubprocessError, UnicodeError) as error:
        print(f"BLOCKED: {error}", file=sys.stderr)
        return 2
    print(json.dumps(evidence, indent=2, sort_keys=True))
    return 0


if __name__ == "__main__":
    sys.exit(main())
