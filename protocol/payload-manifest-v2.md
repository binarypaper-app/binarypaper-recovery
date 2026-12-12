# Payload manifest version 2 (draft)

This additive draft describes the payload package after successful recovery,
authentication and decompression of a [wire 1.0 capsule](1.0/SPEC.md).
Published version 1 packages retain their original interpretation. A reader
MUST validate the entire package before presenting or writing any content.

## Manifest

The single stored root entry `binarypaper-manifest.bin` starts with ASCII
`BPMF` and a one-byte version. Dispatch before testing version-specific
lengths. Version 1 follows the published specification. Zero is invalid.
For versions above 2, report `package.unsupported-manifest-version` and
recommend a newer reader. Never try to recover a subset of unknown contents.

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

Writers emit the manifest first and other entries sorted by UTF-8 path bytes.
Readers accept any order. The version 1 resource limits continue to apply.
Restore all listed components. When both are present, keep the note separate
from the file tree, even if a user file is also named `note.txt`. Resolve
target file system collisions without overwriting, and report any renames.

The [package fixtures](../cli/test/BinaryPaper.Recovery.Tests/Vectors/bpmf-v2/README.md)
exercise the draft separately from the released wire 1.0 conformance suite.
