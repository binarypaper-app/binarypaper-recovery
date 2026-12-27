# Payload manifest version 2: package vectors

Package-level conformance vectors for payload manifest (`BPMF`) version 2, the
manifest for a backup that holds files, one text note or both. See the
[version 2 contract](../../../../../protocol/payload-manifest-v2.md) in recovery kit 1.1.0.

Each `.zip` is a decrypted, decompressed payload package: the input to
validation stage 10.

- `positive/*.zip`: valid version 2 packages. A reader accepts them and
  restores exactly `expect.note` and `expect.files` (paths after the `files/`
  prefix, in UTF-8 byte order, with lengths and SHA-256) and
  `expect.displayName`.
- `negative/*.zip`: packages with exactly one defect. A reader rejects them with
  `expect.category` and presents nothing.
- `vectors.json` `manifestEncodings`: exact manifest bytes for a display name.

- `portable.json` includes 19 base64 packages covering the three component
  combinations and settings with absent, unknown or malformed fields.
  `valid` distinguishes recoverable contents from malformed manifests.

The package bytes were generated with
Python's `zipfile`, independently of every BinaryPaper writer. Do not edit them
by hand: `vectors.json` pins every package's length and SHA-256, and the tests
check them. Some vectors hold raw name bytes that ZIP libraries rewrite (`\`) or
collapse (duplicate names), so a reader must judge names from the central
directory itself.

`BpmfV2VectorTests` runs every vector.
