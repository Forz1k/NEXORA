# System Care read-only pilot

Two pure Rust predicates mirror the V9 C# MSBuild and HotSpot report checks,
including the exact filename, PID, bounded header/tail and end marker. The
same 26 synthetic cases are tested by Cargo and by
`Nexora.Foundation.Tests` against the existing managed implementation.
The fixtures contain neither user paths nor user diagnostic content. No
parity is claimed for any other V9 rule, or outside this corpus and the
specified format bounds.

The Win32 scanner opens an explicitly chosen absolute local DOS path on a
fixed NTFS drive. It refuses root-only, relative and UNC/device paths,
untrusted reparse or offline directory components, aliases and unverified
handle identity. The path limit is 4,096 UTF-16 code units, with at most
64 directory components. Internal Win32 calls use the extended DOS
prefix, preserving support for valid long paths. It holds attributes-only
handles on verified directory components without write/delete sharing,
enumerates a single directory without recursion, and checks each file
handle for ordinary same-volume, single-link attributes. Access, path or
format failures fail closed. No filenames or file contents are returned.
Reaching the configured entry budget marks the output truncated, even
when there happened to be exactly that number of entries.

`eligible_files` in the scanner means *ordinary single-link files
observed*, not verified cleanup candidates; `logical_bytes` is their
sampled total length, not freed space. Scanner counts are not stable across
concurrent activity. The two validators inspect caller-supplied bytes only,
independently of the scanner. None of these APIs creates a managed cleanup
receipt; age/consent/content/identity protections in the existing C#
cleanup engine remain the only deletion path. Non-Windows scans return
Unsupported and are not emulated.

Implementation references: Microsoft's [reparse-point I/O guidance],
[CreateFileW], [GetFinalPathNameByHandleW], and [NTFS volume detection].
The implementation uses only Rust std and system calls; no external
cleanup rules or dependencies were imported.

[reparse-point I/O guidance]: https://learn.microsoft.com/en-us/windows/win32/fileio/reparse-points-and-file-operations
[CreateFileW]: https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-createfilew
[GetFinalPathNameByHandleW]: https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-getfinalpathnamebyhandlew
[NTFS volume detection]: https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-getvolumeinformationbyhandlew

## V11 native scanner (read only)

The cursor walks one explicit local NTFS directory with a serial depth-first traversal. The root
is pinned and each enumeration is bound to an already verified directory handle. Each active
directory uses one 16 KiB, 8-byte-aligned buffer; a batch never stores a collection of visited
entries. The next batch continues the same Win32 enumeration, without revisiting the prefix.
The cursor reports cumulative counts only. There are no output paths, file contents, or deletion
operations. Windows does not promise a stable directory snapshot while it is being modified.

A visited entry is counted once in this model's outcome counters: eligible ordinary file, folder
entered, skipped by policy, or could not be verified. An enumeration stream failure is reported
separately because it may cover unknown entries. Therefore
visited = eligible_files + directories_visited - 1 + skipped_by_policy + inaccessible
for successfully returned batches. Completion means exhausted **within policy**, not that every
file was eligible or streams were error-free. Depth-limited directories count as policy exclusions.
LimitReached implies at least one observed additional entry; an exact budget match at end returns
Complete. The Rust API caps a batch at 4,096 entries, total at 2,000,000 entries, depth at 32,
and path length at 4,096 UTF-16 code units. An integrating consumer may impose stricter limits.

The scanner permits normalized local drive paths only. It rejects UNC/device path spellings,
special components (including ADS syntax), reparse/offline entries, hard links to files, unknown
file attributes and non-fixed/non-NTFS volumes. A child handle must match the directory record's
identity, volume and expected final name before use. Identity checks reduce races; they do not
make the counts a security token or authorize later deletion. Cancellation is cooperative and
closes pinned handles at the next safe boundary; an in-flight Windows call can delay it. Closing
the cursor also releases resources. Preferred consumer lifecycle: one bounded worker per active
scan with explicit close on cancellation, completion, view switch, or exit.

The resumable backend uses Microsoft's [GetFileInformationByHandleEx](https://learn.microsoft.com/windows/win32/api/winbase/nf-winbase-getfileinformationbyhandleex)
and [FILE_ID_BOTH_DIR_INFO](https://learn.microsoft.com/windows/win32/api/winbase/ns-winbase-file_id_both_dir_info).
The prior std::fs backend remains available with its original non-recursive API. FindFirstFileExW
with LARGE_FETCH is a candidate for an equal-safety benchmark, not an implemented or measured
fallback. No arbitrary volume enumeration, USN/MFT read, or added privileges.

Automated Windows cases cover exactly exhausted and genuinely capped batches, empty roots,
nested long Unicode paths, excluded hard links, cancellation and release of directory handles.
The existing symlink test now checks the V11 cursor too; it remains opt-in because it requires a
disposable Windows account allowed to create symbolic links. A cross-compile is not a Windows
execution result, and neither replaces physical, junction, removable, or live-race validation.

### Additional pure format checks (V11)

- Completed MSI verbose report: matches WindowsDiagnosticFiles.IsCompletedMsiLog including its
  Latin-1/UTF-16LE selection, bounded head/tail samples and explicit completion marker.
- Application Minidump: matches WindowsDiagnosticFiles.IsApplicationMiniDump including the flag
  allowlist, required stream types, bounds, and directory overlap checks.
- Wallpaper PNG: matches WallpaperLibrary.Parse chunk structure, CRC and bounded geometry;
  reports dimensions without decoding image data. Structural acceptance is not evidence that
  image data will decode.

The fixtures in asset-format-parity-v11.tsv are expected outputs recorded from the actual
managed routines in a .NET Release build, not guessed identities or a new format definition.
These functions do not open files, make deletion or trust decisions, replace any managed
application paths, or change the V10 FFI validator IDs. The full MP4 gate is currently managed;
a superficial signature probe would not be a faithful port.

## V15 Windows fixture executor

Restricted to the Windows unit-test harness, independent of the product DLL,
Runtime, scanner observations, and managed removal path. The unit test creates
a new directory below a checked fixed NTFS temporary directory, pins the
ancestors, and creates three fixed synthetic files with Win32 CREATE_NEW. Each
new leaf handle must match its exact canonical path and the pinned NTFS volume
before any writing or teardown disposition is armed. If unverified, close it
without writing or requesting disposition. All deletion-capable handles belong
to those original generated files. Neither the unit test nor a fixture plan
accepts a path argument, external handle, IPC request, or scanner result. The
enclosing disposable stand may collect the test directory; the executor has no
directory-deletion operation.

An approved, consumed plan carries its fixture's identity, the chosen modes,
file identities, timestamps, and exact bounded snapshots. It rejects a
different fixture, refuses altered contents, non-ordinary files, multiple
links/streams, unsafe paths and unverified metadata. Cancellation is checked
before each item and immediately before submitting its operation. Windows
FILE_DISPOSITION_INFO is set on the original owned handle, then its actual
close and absence are checked before counting the bytes. A disposition alone
does not count as a verified result or space recovered. An unexpected error
cannot redirect the operation to another path. Teardown can close or remove
only the originally created test-file handles; preserved items are asserted
unchanged before teardown.

Windows CI can run the exact constrained test filter
windows::fixture_executor::tests:: with --test-threads=1. MSVC compilation from
Linux is not execution evidence. Managed cleaning is unchanged and no Rust
wallpaper preview, browser/user data, or system cleanup is authorized.
