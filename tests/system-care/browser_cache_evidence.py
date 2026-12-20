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
