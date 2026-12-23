"""Stage offline legal material from the actual Rust 1.100.1 sysroot. No binaries."""
import argparse
import hashlib
from pathlib import Path

# rust-lang dist 2026-11-27, stable rustc x86_64-pc-windows-msvc (SHA-256
# 89d7f3846c892f5c025dfbb8b9a0291895cf51c80441b9e9e4a1139b7218ea6c);
# rust-src (7fa2b6310c255785f6567c5745b38a7c75070703f777d0c8c53a867019b31128).
# Update alongside a separately reviewed toolchain change. Full std copyright index,
# its license texts and the distinct bundled compiler-builtins and libm notices.
PINS = {
    'COPYRIGHT-library.html': ('share/doc/rust/COPYRIGHT-library.html',
        '626556344c12679d7cab2c1aa2ce80de01937b62c2c88c62f0650a469be18799'),
    'licenses/Apache-2.0.txt': ('share/doc/rust/licenses/Apache-2.0.txt',
        '074e6e32c86a4c0ef8b3ed25b721ca23aca83df277cd88106ef7177c354615ff'),
    'licenses/BSD-2-Clause.txt': ('share/doc/rust/licenses/BSD-2-Clause.txt',
        'f32fb3b417a194167cfad068223fc975ba96c5960513a10f66a3c28720aec1df'),
    'licenses/CC-BY-SA-4.0.txt': ('share/doc/rust/licenses/CC-BY-SA-4.0.txt',
        '23ee78c8bae49cf08ea2f0c84945c66b987ebe4520881fb51b3dad4fb43d07c2'),
    'licenses/GCC-exception-3.1.txt': ('share/doc/rust/licenses/GCC-exception-3.1.txt',
        'a3966c9410ef94a1efbfa9ec04e9c1994026a70623fbf0885ce36737bfba3b54'),
    'licenses/GPL-2.0-only.txt': ('share/doc/rust/licenses/GPL-2.0-only.txt',
        '54b212ba1f97f6948fa5486239ab505dd820b02e50cbfd296b4062c8609a70af'),
    'licenses/GPL-3.0-or-later.txt': ('share/doc/rust/licenses/GPL-3.0-or-later.txt',
        '05315fce6c35f79b8a35454828995fa26336f235895ac64557abc028f4ffcea2'),
    'licenses/ISC.txt': ('share/doc/rust/licenses/ISC.txt',
        '0ff61769b238634e042ab759dddfd104a8e69d091e3600ae3410e401a6164381'),
    'licenses/LLVM-exception.txt': ('share/doc/rust/licenses/LLVM-exception.txt',
        'e34c58338bd89d43e709e226610d8f32b3e3c47f4ad9a99a8dc1d4ac7842488e'),
    'licenses/MIT.txt': ('share/doc/rust/licenses/MIT.txt',
        'b85dcd3e453d05982552c52b5fc9e0bdd6d23c6f8e844b984a88af32570b0cc0'),
    'licenses/NCSA.txt': ('share/doc/rust/licenses/NCSA.txt',
        '39cb0234065c92b9e6cee3830cbb52b1aa289aa8fe9ba2e66730fec5cf05c630'),
    'licenses/OFL-1.1.txt': ('share/doc/rust/licenses/OFL-1.1.txt',
        '8eea8287e5876b539670cadb82e99f9a7afddec6f6730811be1daf25d2e9bcfd'),
    'licenses/Unicode-3.0.txt': ('share/doc/rust/licenses/Unicode-3.0.txt',
        'f5062c9a188d81dfe66b56db4182dcf9e4b17c0d9b0d311a8e20b3a1b075c443'),
    'compiler-builtins-LICENSE.txt': ('lib/rustlib/src/rust/library/compiler-builtins/LICENSE.txt',
        'ab6eec6caf0fa5775e411c7a8bc6a45c4ef2956b0980b157ab74fc5cd62a928b'),
    'libm-LICENSE.txt': ('lib/rustlib/src/rust/library/compiler-builtins/libm/LICENSE.txt',
        '3823dda7cf046602f4b4e77ec8e227863dc4736037cc85bb33d9f19febe16bb7'),
}


def stage(sysroot, destination):
    # Fixed paths, bounded content, verify the very bytes published; do not recurse or
    # trust a filename/manifest from the incoming package. Never reuse an output.
    verified = {}
    for name, (relative, expected) in PINS.items():
        with (sysroot / relative).open("rb") as f:
            data = f.read(4 * 1024 * 1024 + 1)
        if len(data) > 4 * 1024 * 1024 or hashlib.sha256(data).hexdigest() != expected:
            raise ValueError(f"Missing or changed Rust 1.100.1 notice: {name}")
        verified[name] = data
    destination.mkdir()
    (destination / "licenses").mkdir()
    for name, data in verified.items():
        with (destination / name).open("xb") as f:
            f.write(data)
    print(f"Verified and staged {len(verified)} pinned Rust notices")


if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("sysroot", type=Path)
    p.add_argument("destination", type=Path)
    args = p.parse_args()
    stage(args.sysroot, args.destination)
