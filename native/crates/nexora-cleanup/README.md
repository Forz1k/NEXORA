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
