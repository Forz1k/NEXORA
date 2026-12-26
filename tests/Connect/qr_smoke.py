"""Linux actual owner-console QR E2E; existing system libzbar decodes printed symbol.
No new app/test dependency or network service; no non-loopback listener, no transcript saved.
Optional evidence image rasterizes the actual terminal cells, not a physical screenshot.
"""
import argparse
import ctypes as C
from ctypes.util import find_library
import http.client
import json
import os
from pathlib import Path
import pty
import re
import select
import signal
import struct
import subprocess
import termios
import time
from urllib.parse import urlsplit
import zlib
from tls_fixture import args, context, fixtures

p = argparse.ArgumentParser()
p.add_argument("--dotnet", default="dotnet")
p.add_argument("--dll", required=True)
p.add_argument("--qr-image", type=Path)
a = p.parse_args()
checks = 0


def check(ok, name):
    global checks
    assert ok, name
    checks += 1
    print("PASS", name, flush=True)


def decode_qr(rows, image_path=None):
    """Independent ZBar QR decoder receives a grayscale bitmap of actual console cells."""
    side = len(rows)
    assert 29 <= side <= 41
    assert all(len(r) == 2 * side and all(c in " █" for c in r) and r[::2] == r[1::2] for r in rows)
    # Use integer pixel magnification only; no smoothing, correction or changes to symbol.
    scale = 8
    width = side * scale
    pixels = b"".join(
        b"".join((b"\x00" if c == "█" else b"\xff") * scale for c in row[::2]) * scale
        for row in rows
    )
    library = find_library("zbar")
    if not library:
        raise RuntimeError("Independent system libzbar not available; QR decode NOT_RUN")
    lib = C.CDLL(library)
    def sig(name, result, *arguments):
        method = getattr(lib, name)
        method.restype = result
        method.argtypes = arguments
        return method
    ptr, uint, ulong, integer = C.c_void_p, C.c_uint, C.c_ulong, C.c_int
    scanner_create = sig("zbar_image_scanner_create", ptr)
    scanner_destroy = sig("zbar_image_scanner_destroy", None, ptr)
    set_config = sig("zbar_image_scanner_set_config", integer, ptr, integer, integer, integer)
    image_create = sig("zbar_image_create", ptr)
    image_destroy = sig("zbar_image_destroy", None, ptr)
    set_format = sig("zbar_image_set_format", None, ptr, ulong)
    set_size = sig("zbar_image_set_size", None, ptr, uint, uint)
    set_data = sig("zbar_image_set_data", None, ptr, ptr, ulong, ptr)
    scan = sig("zbar_scan_image", integer, ptr, ptr)
    first = sig("zbar_image_first_symbol", ptr, ptr)
    next_symbol = sig("zbar_symbol_next", ptr, ptr)
    data = sig("zbar_symbol_get_data", ptr, ptr)
    length = sig("zbar_symbol_get_data_length", uint, ptr)
    kind = sig("zbar_symbol_get_type", integer, ptr)
    version = sig("zbar_version", integer, C.POINTER(uint), C.POINTER(uint))
    major, minor = uint(), uint()
    assert version(C.byref(major), C.byref(minor)) == 0
    scanner = scanner_create()
    image = image_create()
    assert scanner and image
    try:
        # ZBAR_NONE=0, ZBAR_QRCODE=64, ZBAR_CFG_ENABLE=0.
        assert set_config(scanner, 0, 0, 0) == 0 and set_config(scanner, 64, 0, 1) == 0
        set_format(image, int.from_bytes(b"Y800", "little"))
        set_size(image, width, width)
        buffer = C.create_string_buffer(pixels)
        set_data(image, C.cast(buffer, ptr), len(pixels), None)
        assert scan(scanner, image) == 1
        symbol = first(image)
        assert symbol and kind(symbol) == 64 and not next_symbol(symbol)
        text = C.string_at(data(symbol), length(symbol)).decode("ascii")
    finally:
        image_destroy(image)
        scanner_destroy(scanner)
    if image_path is not None:
        # Lossless grayscale PNG of precisely the independently decoded pixels.
        def chunk(name, body):
            return struct.pack(">I", len(body)) + name + body + struct.pack(">I", zlib.crc32(name + body))
        image_path.write_bytes(b"\x89PNG\r\n\x1a\n" +
            chunk(b"IHDR", struct.pack(">IIBBBBB", width, width, 8, 0, 0, 0, 0)) +
            chunk(b"IDAT", zlib.compress(b"".join(b"\x00" + pixels[i:i + width] for i in range(0, len(pixels), width)))) +
            chunk(b"IEND", b""))
    return text, f"libzbar {major.value}.{minor.value}"


with fixtures(a.dotnet, "ordinary") as f:
    master, slave = pty.openpty()
    termios.tcsetwinsize(slave, (55, 100))
    # Cloud shell has NO_COLOR=1; this private synthetic terminal intentionally tests
    # a color-capable console without altering the parent shell or owner environment.
    test_env = dict(os.environ, TERM="xterm-256color", LANG="C.UTF-8")
    test_env.pop("NO_COLOR", None)
    proc = subprocess.Popen(args(a.dotnet, a.dll, f, stdin=False), stdin=slave, stdout=slave, stderr=slave,
                            env=test_env)
    observed = bytearray()

    def until(marker, start=0):
        deadline = time.monotonic() + 10
        while observed.find(marker, start) < 0:
            assert time.monotonic() < deadline, "Expected owner-console response absent"
            if select.select([master], [], [], .1)[0]:
                observed.extend(os.read(master, 8192))
        return observed.find(marker, start)

    def send(command, marker):
        start = len(observed)
        os.write(master, (command + "\n").encode())
        end = until(marker, start)
        return bytes(observed[start:end + len(marker)])

    def qr():
        block = send("qr", b"approve the matching request ID.")
        match = re.search(rb"QR_BEGIN (\d+)\r?\n(.*?)QR_END", block, re.S)
        assert match, "Actual owner QR was not printed"
        n = int(match.group(1))
        rows = match.group(2).decode("utf-8").splitlines()
        assert len(rows) == n
        # Terminfo can emit 256-color SGR for these same standard palette entries.
        sgr = re.findall(rb"\x1b\[[0-9;]*m", block[:match.start()])
        black = any(x in (b"\x1b[30m", b"\x1b[38;5;0m") for x in sgr)
        white = any(x in (b"\x1b[107m", b"\x1b[47m", b"\x1b[48;5;15m", b"\x1b[48;5;7m") for x in sgr)
        if not (black and white):
            print("QR SGR sequence diagnostics:", sgr, flush=True)
        check(black and white, "actual terminal uses dark foreground / light background")
        after = re.findall(rb"\x1b\[[0-9;]*m", block[match.end():])
        check(any(x in (b"\x1b[m", b"\x1b[0m", b"\x1b[39;49m") for x in after),
              "terminal colors reset after QR before ordinary owner prompt")
        assert f["password"].encode() not in block
        return rows

    def request(method, path, body=None, headers=None, custom_origin=None):
        target = urlsplit(decoded)
        conn = http.client.HTTPSConnection(target.netloc, context=context(f), timeout=5)
        h = dict(headers or {})
        if method == "POST":
            h.update({"Content-Type": "application/json", "Origin": custom_origin or decoded})
            body = json.dumps(body)
        try:
            conn.request(method, path, body=body, headers=h)
            response = conn.getresponse()
            return response.status, response.read()
        finally:
            conn.close()

    try:
        until(b"Certificate password (not echoed): ")
        deadline = time.monotonic() + 3
        while termios.tcgetattr(slave)[3] & termios.ECHO:
            assert time.monotonic() < deadline
            time.sleep(.02)
        os.write(master, (f["password"] + "\n").encode())
        until(b"Owner console:")
        expected = next(x for x in observed.decode(errors="replace").splitlines() if x.startswith("CONNECT https://")).split()[1]
        rows = qr()
        decoded, decoder = decode_qr(rows, a.qr_image)
        check(decoded == expected and urlsplit(decoded).hostname == "127.0.0.1" and
              decoded == "https://127.0.0.1:" + str(urlsplit(decoded).port),
              "independent " + decoder + " actual terminal QR decode equals exact bound HTTPS origin only")
        # Never connect if the decoded destination is not the verified synthetic listener.
        status, page = request("GET", "/")
        check(status == 200 and b"NEXORA" in page, "decoded origin opens intended authenticated HTTPS page")
        check(request("GET", "/qr")[0] == 404 and request("GET", "/?code=00000000")[0] == 403,
              "no HTTP QR endpoint, URL query still denied")
        check(request("POST", "/v1/pair", {"code": "00000000", "label": "Fixture"})[0] == 403,
              "QR command did not issue an invitation")
        invite = send("invite", b"(90s)")
        code = re.search(rb"INVITE (\d{8}) \(90s\)", invite).group(1).decode("ascii")
        second = qr()
        second_decoded, _ = decode_qr(second)
        check(rows == second and second_decoded == decoded and code not in decoded,
              "same QR after separate invitation, no pairing code in QR")
        check(request("POST", "/v1/pair", {"code": code, "label": "Fixture"},
                      custom_origin="https://unused.invalid")[0] == 403, "foreign Origin still denied")
        status, data = request("POST", "/v1/pair", {"code": code, "label": "Fixture"})
        assert status == 200
        pending = json.loads(data)
        until(("REQUEST " + pending["id"]).encode())
        status, data = request("POST", "/v1/claim", {}, {"X-Nexora-Proof": pending["ticket"]})
        check(status == 200 and json.loads(data) == {"status": "waiting", "session": None},
              "QR plus code remains pending until explicit owner approval")
        send("approve " + pending["id"], b"APPROVED")
        status, data = request("POST", "/v1/claim", {}, {"X-Nexora-Proof": pending["ticket"]})
        grant = json.loads(data)
        assert status == 200 and grant["status"] == "connected"
        check(request("POST", "/v1/status", {}, {"X-Nexora-Proof": grant["session"]})[0] == 200,
              "owner approval still required to obtain actual session")
        send("revoke " + pending["id"], b"REVOKED")
        check(request("POST", "/v1/status", {}, {"X-Nexora-Proof": grant["session"]})[0] == 403,
              "revocation still ends QR-origin session")
        termios.tcsetwinsize(slave, (55, 45))
        # A normal terminal delivers SIGWINCH; this non-controlling, test-owned PTY
        # explicitly sends it only to its own worker, so .NET invalidates cached size.
        proc.send_signal(signal.SIGWINCH)
        time.sleep(.05)
        narrow = send("qr", b"approve the matching request ID.")
        check(b"QR_BEGIN " not in narrow and b"QR_UNAVAILABLE;" in narrow and decoded.encode() in narrow,
              "narrow terminal falls back to exact HTTPS text URL")
        os.write(master, b"quit\n")
        check(proc.wait(timeout=5) == 0, "ordinary QR owner console normal exit")
        check(f["password"].encode() not in observed, "test-owned password not echoed")
    finally:
        if proc.poll() is None:
            try:
                os.write(master, b"quit\n")
                proc.wait(timeout=4)
            except (OSError, subprocess.TimeoutExpired):
                proc.terminate()
                try:
                    proc.wait(timeout=3)
                except subprocess.TimeoutExpired:
                    proc.kill()
                    proc.wait(timeout=3)
        os.close(master)
        os.close(slave)
# Separate fresh, test-owned ordinary session verifies explicit no-color fallback
# even though the synthetic PTY has enough width for the symbol.
with fixtures(a.dotnet, "ordinary") as f:
    master, slave = pty.openpty()
    termios.tcsetwinsize(slave, (55, 100))
    proc = subprocess.Popen(args(a.dotnet, a.dll, f, stdin=False), stdin=slave, stdout=slave, stderr=slave,
                            env=dict(os.environ, TERM="xterm-256color", LANG="C.UTF-8", NO_COLOR="1"))
    observed = bytearray()
    try:
        until(b"Certificate password (not echoed): ")
        deadline = time.monotonic() + 3
        while termios.tcgetattr(slave)[3] & termios.ECHO:
            assert time.monotonic() < deadline
            time.sleep(.02)
        os.write(master, (f["password"] + "\n").encode())
        until(b"Owner console:")
        expected = next(x for x in observed.decode(errors="replace").splitlines() if x.startswith("CONNECT https://")).split()[1]
        no_color = send("qr", b"approve the matching request ID.")
        check(b"QR_BEGIN " not in no_color and b"QR_UNAVAILABLE;" in no_color and expected.encode() in no_color,
              "NO_COLOR console gets exact text URL, no unscannable symbol")
        check(f["password"].encode() not in observed, "fallback test-owned password not echoed")
        os.write(master, b"quit\n")
        check(proc.wait(timeout=5) == 0, "NO_COLOR owner console normal exit")
    finally:
        if proc.poll() is None:
            try:
                os.write(master, b"quit\n")
                proc.wait(timeout=4)
            except (OSError, subprocess.TimeoutExpired):
                proc.terminate()
                try:
                    proc.wait(timeout=3)
                except subprocess.TimeoutExpired:
                    proc.kill()
                    proc.wait(timeout=3)
        os.close(master)
        os.close(slave)
print("TOTAL", checks)
