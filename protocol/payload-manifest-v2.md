# Payload manifest version 2

**Released in recovery kit 1.1.0.** This contract adds a second manifest
version to [capsule wire 1.0](1.0/SPEC.md). The frame, preamble, protection,
compression and erasure rules stay unchanged. The version 1 package rules
remain frozen. At stage 10, after recovery, authentication and decompression,
dispatch by manifest version. For version 2 this document replaces the
manifest and layout rules in section 10.6. A reader MUST validate the entire
package before presenting or writing any content.

The key words MUST, MUST NOT, SHOULD and MAY have the [BCP 14 meanings](1.0/SPEC.md#conventions).

A writer MUST use the lowest manifest version that represents the contents
and required metadata. A note alone or files alone without settings use
version 1. A note with files, or any selection with creation settings, uses
version 2. An empty or Unicode White_Space-only note is absent for writing.

## Manifest

The single stored root entry `binarypaper-manifest.bin` starts with ASCII
`BPMF` and a one-byte version. Dispatch before testing version-specific
lengths. Version 1 follows the published specification. Zero is invalid.
For versions above 2, report `package.unsupported-manifest-version` and
recommend a newer reader. Never try to recover a subset of unknown contents.
The reference CLI returns exit code 50 for both unsupported and malformed
manifests. Use the category name to distinguish them.

After version 2, read these fields in order. Integers are unsigned big-endian.

1. A one-byte count, followed by that many one-byte component identifiers.
   The only valid sequences including the count are `01 01` (files),
   `01 02` (note) and `02 01 02` (both).
2. A two-byte length from 1 through 65535, followed by exactly that many
   bytes of valid UTF-8 display name. Reject all-whitespace names. This name
   is untrusted display text and MUST NOT be used as an extraction path.
3. Either end of entry, or a two-byte length from 1 through 256, followed by
   exactly that many bytes of opaque creation settings and end of entry.
   A reader MUST check the boundary and MUST recover valid contents regardless
   of settings schema or values. Settings are never an output file.

Missing or duplicate manifests, bad magic, malformed lengths, truncation,
invalid type sequences and extra bytes are `package.manifest-invalid`.

The maximum manifest length is 65,803 bytes. For example, these are the
complete bytes for files and a note named `bundle` without settings.

```text
42 50 4D 46 02 02 01 02 00 06 62 75 6E 64 6C 65
```

## Entries and recovery

Apply the wire 1.0 stored ZIP constraints. Inspect raw names without library
path rewriting. Check every entry for a valid UTF-8 relative path with slash
separators, no drive prefix, backslash, empty, dot or parent segments. Require
regular, unencrypted, stored files. Reject directory entries and duplicate
names. Compare bytes exactly, preserving case and Unicode normalization
differences. Violations are `package.invalid-entry`.

The component list MUST match the following entries exactly. Missing or
unlisted components or additional entries are `package.manifest-invalid`.

- Files require at least one entry prefixed with the exact bytes `files/`.
  Strip this prefix once and validate each remaining relative path.
- A note requires exactly one root `note.txt`. Decode its bytes strictly as
  UTF-8, preserving line endings. Reject invalid text as `package.invalid-entry`.
  Writers store the note without a byte-order mark. Readers accept any
  valid UTF-8 note, including whitespace-only text.

Writers emit the manifest first and other entries sorted by UTF-8 path bytes.
Readers accept any order. Writers set ZIP flag bit 11 for non-ASCII names
and may set it for ASCII names. Readers decode names as UTF-8 regardless
of the flag. Writers use the DOS timestamp 1980-01-01 00:00:00 and omit
ZIP comments and ZIP64 records. The package holds at most 65,535 entries,
each path at most 65,535 UTF-8 bytes. The version 1 resource limits apply.
Restore all listed components. When both are present, keep the note separate
from the file tree, even if a user file is also named `note.txt`. Resolve
target file system collisions without overwriting, and report any renames.

The [package fixtures](../cli/test/BinaryPaper.Recovery.Tests/Vectors/bpmf-v2/README.md)
exercise stage 10 separately from the frozen wire 1.0 conformance suite.
The reference CLI writes a single component directly in the output directory.
For mixed contents it writes `note.txt` and the file tree under `files/`.
