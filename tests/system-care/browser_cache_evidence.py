"""Recognize narrow Chromium cache layout signals in a disposable browser fixture.

This reports evidence only. No path, URL, cached bytes or index contents leave the
fixture. The result is not an approval to remove files or a structural parser.
"""
import itertools
import re
import stat

BLOCK_INDEX_MAGIC = 0xC103CAC3
BLOCK_DATA_MAGIC = 0xC104CAC3
ENTRY_LIMIT = 512
SIMPLE_NAME = re.compile(r"[0-9a-f]{16}_0")
BLOCK_NAME = re.compile(r"data_[0-9]+")


def _metadata(path):
    item = path.lstat()
    if getattr(item, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT:
        return None
    if stat.S_ISLNK(item.st_mode):
        return None
    return item


def _magic(path):
    try:
        # Only known, small prefixes of regular files in the closed fixture.
        info = _metadata(path)
        if info and stat.S_ISREG(info.st_mode) and info.st_nlink == 1:
            with path.open("rb") as stream:
                raw = stream.read(4)
            return int.from_bytes(raw, "little") if len(raw) == 4 else None
    except OSError:
        pass
    return None


def inspect_closed_cache(path):
    result = {"layout": "unknown", "blockIndexMagic": False, "blockDataFiles": 0,
              "standaloneNames": 0, "inventoryCapped": False}
    try:
        info = _metadata(path)
        if not info or not stat.S_ISDIR(info.st_mode):
            return {**result, "layout": "unavailable"}
        result["blockIndexMagic"] = _magic(path / "index") == BLOCK_INDEX_MAGIC
        for index, entry in enumerate(itertools.islice(path.iterdir(), ENTRY_LIMIT + 1)):
            if index == ENTRY_LIMIT:
                result["inventoryCapped"] = True
                break
            if BLOCK_NAME.fullmatch(entry.name) and _magic(entry) == BLOCK_DATA_MAGIC:
                result["blockDataFiles"] += 1
            if SIMPLE_NAME.fullmatch(entry.name):
                info = _metadata(entry)
                if info and stat.S_ISREG(info.st_mode) and info.st_nlink == 1:
                    result["standaloneNames"] += 1
    except OSError:
        return {**result, "layout": "incomplete"}
    block = result["blockIndexMagic"] and result["blockDataFiles"] > 0
    simple = result["standaloneNames"] > 0
    if block and simple:
        result["layout"] = "mixed-signals"
    elif block:
        result["layout"] = "chromium-blockfile-signature"
    elif simple:
        result["layout"] = "chromium-simple-names-only"
    return result


def move_owned_blockfile_cache(fixture, cache, nonce):
    """Quarantine HTTP cache only within a generated browser fixture; not a cleaner."""
    import os
    from pathlib import Path
    if not fixture.name.startswith("NexoraV9Browser-") or len(nonce) != 24:
        raise ValueError("not a supported generated browser fixture")
    rel = cache.relative_to(fixture)
    if rel.parts[-3:] != ("Default", "Cache", "Cache_Data") or cache == fixture:
        raise ValueError("only the exact owned HTTP-cache directory is supported")
    for item in (cache, *cache.parents):
        mode = _metadata(item)
        if not mode or not stat.S_ISDIR(mode.st_mode):
            raise ValueError("linked/non-directory cache ancestry")
        if item == fixture:
            break
    if not cache.resolve(strict=True).is_relative_to(fixture.resolve(strict=True)):
        raise ValueError("cache is outside the fixture")
    marker = fixture / "fixture.txt"
    identity = _metadata(marker)
    if not identity or not stat.S_ISREG(identity.st_mode) or identity.st_nlink != 1 or identity.st_size != 24:
        raise ValueError("invalid fixture identity")
    if marker.read_text(encoding="ascii") != nonce:
        raise ValueError("fixture identity did not match")
    facts = inspect_closed_cache(cache)
    if facts["layout"] != "chromium-blockfile-signature" or facts["inventoryCapped"]:
        raise ValueError("no uniquely verified Blockfile layout")
    # Default Blockfile stores ordinary files at this level. Unknown link or
    # subdirectory layouts are untested; refuse instead of moving a wider tree.
    count = 0
    for entry in cache.iterdir():
        mode = _metadata(entry)
        if not mode or not stat.S_ISREG(mode.st_mode) or mode.st_nlink != 1 or count >= ENTRY_LIMIT:
            raise ValueError("nonordinary cache content")
        count += 1
    quarantine = Path(fixture, "qa-http-cache-quarantine")
    if os.path.lexists(quarantine):
        raise ValueError("fixture quarantine already exists")
    # The browser child has already returned. Windows will refuse this if
    # remaining handles disallow rename; never change their state to force it.
    os.rename(cache, quarantine)
    if cache.exists() or not quarantine.is_dir():
        raise OSError("the fixture cache did not move as a unit")
    return count
