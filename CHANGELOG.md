# Changelog

All notable changes to the BinaryPaper Recovery Kit are recorded here.

The kit version follows [Semantic Versioning](https://semver.org/) and is **independent
of the capsule wire version** it describes. A patch release may fix a CLI or editorial
defect without changing wire behavior; a minor release may add tests or tooling while
still describing the same wire version. Every release states which capsule wire
version it recovers.

Release tags and assets are immutable. A superseded release is marked here; it is
never replaced or deleted.

## [recovery-kit-v1.1.0]

Recovers capsule wire 1.0 with payload manifest versions 1 and 2.

### Clarified

- Erratum E-1.0-001: the values of the padding bytes after `preamble + body` are
  unspecified. Creators should fill them with secure random bytes; readers discard
  them, so zero-filled capsules remain valid. No reader behavior changes.

### Improved

- The closer look supplements the original image and blur passes with two
  local-contrast variants to recover codes with soft edges and print texture.
  The quick sweep is unchanged. Variants share the existing page time budget
  and image-size bounds, retain only clean native decodes, and can be disabled
  with `ImagePolicy.EnhanceContrast`.

### Added

- Reads [payload manifest version 2](protocol/payload-manifest-v2.md)
  for files, one note or both. The reader checks the optional settings
  boundary and excludes settings from exports. The manifest declares the
  presence of `note.txt` and user files under the exact prefix `files/`. Reserved names match by exact bytes. Manifest grammar, entry rules
  (judged on the raw ZIP central directory, so a `\` or a duplicated name cannot be hidden by
  a ZIP library), layout and note UTF-8 are checked in that order before anything is
  presented. `RestoredContent` gains `ManifestVersion` and `HasFilesAndNote`; for mixed backups,
  `Entries` holds the files without their `files/` prefix and `TextNote` the note. A caller
  that shows only `Entries` would drop the note, so applications must present both. The CLI
  writes `note.txt` and a `files/` folder. Version 1 parsing is unchanged.
- New stage-10 category `package.unsupported-manifest-version` for a manifest version above
  2. It always carries `RequiresNewerReader` and shares exit code 50 with malformed manifests. The enum member is appended, so existing members keep
  their numeric values. Manifest version 2 itself is no longer reported as needing a newer
  reader.
- Output never overwrites a recovered file: names that clash after Unicode NFC normalization
  and case folding get a ` (2)` suffix and are reported, and the `RECOVERED.txt` sidecar
  moves aside rather than replace a recovered file of that name. Previously the second of two
  such entries silently replaced the first on case-insensitive file systems.
- `RecoveryException.RequiresNewerReader` and `RejectedFrame.RequiresNewerReader`
  mark input that declares something newer than this reader implements: a frame
  wire version above 1.0, an unregistered `erasure_alg`, an unregistered
  `aead_alg`/`kdf_alg`/`compression_alg`, or a payload manifest version above the highest
  this reader implements.
  Applications can tell people to update instead of implying damage. It is a
  qualifier only: stable categories, stages and exit codes are unchanged, and
  older versions or illegal combinations of known identifiers stay plain
  malformation. The CLI prints update guidance alongside such errors. An
  unregistered `kdf_alg` is now classified before the per-mode combination rules,
  and the manifest version is read before the version-1 length rule.
- Image reader callers can disable equal-size lattice neighbor prediction with
  `ImagePolicy.PredictNeighbours` while retaining rectification of detected
  symbols. This avoids unnecessary searches on irregular arrangements and mixed
  symbol sizes. The default and CLI recovery behavior are unchanged; byte, pixel,
  time and symbol-attempt bounds still apply.

## [recovery-kit-v1.0.1]

A patch release. Still recovers **capsule wire version 1.0**. No wire meaning changes,
and the specification and every earlier conformance vector are byte-identical to
`recovery-kit-v1.0.0`; one image vector is added.

Released by the `recovery-kit-v1.0.1` tag; the release page carries the date, the
archives, their checksums and their build provenance. `recovery-kit-v1.0.0` is not
withdrawn: it recovers everything it recovered before, but it reads a full, densely packed
page image incompletely (first item below), so prefer 1.0.1 for page images.

### Fixed

- **A full, densely packed page image read few or no codes.** A clean rendering of an A4
  sheet of 63 version-26 codes six modules apart decoded 0 codes in the sweep and 10 after
  the closer look; a 39-code sheet decoded 18. On such a lattice the corner markers of
  neighbouring codes form many false candidate triples. The sweep asked the decoder to
  report failed candidates too, and those filled its 64-result limit before the real codes
  were tried. The sweep now asks only for clean decodes, under the decoder's full
  255-result limit; the closer look, which needs the located-but-unread positions, makes
  that read in addition to the locating one whenever the locating read reports a failure.
  Both sheets now read completely in the sweep alone. Every page that already read
  returns the same codes as before.
- **The closer look spent seconds per blank position.** Neighbour prediction walked off
  the edge of the code lattice into the page margin, and each blank position paid the
  whole rectify-and-retry ladder to find nothing, so a page the sweep had already read out
  could still take tens of seconds, or its whole time budget. A predicted position whose
  texture is under a quarter of the decoded code that predicted it is now passed over.
  Located positions are always tried, and no code in the page corpus or the image vectors
  is lost.

### Added

- `image-dense-page-png`, an image conformance vector: 66 same-size codes packed seven to
  a row, six modules apart. A reader implementing image decoding must decode all of them.
  The generator refuses to write it unless a capped read that reports failed candidates
  falls short on it, so the fixture is guaranteed to exercise the hazard.

## [recovery-kit-v1.0.0]

The first release. Recovers **capsule wire version 1.0** (`format_major = 1`,
`format_minor = 0`).

Released by the `recovery-kit-v1.0.0` tag; the release page carries the date, the
archives, their checksums and their build provenance. From this tag onward the
specification and the conformance vectors are authoritative for wire version 1.0, and
its meanings do not change.

### Added

- Public, deterministic boundary recipes and measurements covering parameter limits,
  missing source codes, encrypted capacity, large decompressed output, and UTF-8 paths.
  Release rehearsals retain the complete artifacts and cross-platform measurement evidence.
- Network-disabled PNG/JPEG recovery drills in isolated containers, with checksum-verified
  archives and recorded output hashes. The SBOM includes the exact bundled .NET runtimes.

- **The specification.** `protocol/1.0/` defines capsule wire version 1.0 byte by byte,
  with the required reader behaviour, the validation order, the stable failure categories,
  and the threat model in `SECURITY-CONSIDERATIONS.md`. `protocol/registries/` pins the
  algorithm and recovery-profile identifiers.
- **The two erasure codes it depends on, carried in full.** `protocol/1.0/codecs/` vendors the
  normative `erasure16` 0.1.1 and `ldpc-staircase` 0.1.2 specifications, and
  `cli/src/BinaryPaper.Recovery.Codecs/` vendors the `erasure16-dotnet` 0.1.1 and
  `ldpc-staircase-dotnet` 0.1.3 reference implementations, both verbatim and under Apache-2.0
  with attribution intact. Those projects are not published yet, and a recovery promise that
  depends on a document or a package you cannot obtain is not a recovery promise.
- **The conformance suite.** 54 machine-checkable vectors — 7 positive, 40 negative, 5
  image and 2 image-negative — each with a manifest, all hash-pinned from a single
  aggregate `MANIFEST.json`.
- **The reference recovery tool.** `binarypaper inspect`, `recover` and `verify-vectors`,
  reading PNG/JPEG page images and raw `.bpq` frames, entirely offline.
- **Release machinery.** Self-contained archives for six platforms, a source archive, an
  SPDX SBOM, `SHA256SUMS`, a publication audit over the tree and the full history, a vector
  integrity check, and an offline recovery drill run against the artifact being published.
- Repository governance: license, notice, security policy, contribution terms, and
  trademark terms.
- Recovery from photographed pages, not only scanned ones. Every located symbol is
  rectified and retried across sampling densities, blur levels and binarizers, and a
  symbol that decodes is used to predict its lattice neighbours, so symbols whose own
  finder patterns were never detected are still lifted out of the page.
- **A time bound on page-image decoding**, defaulting to 120 seconds and configurable with
  `--max-image-seconds` (`0` disables it). The retry ladder above stops at the first clean
  decode, so it costs least on pages that read and most on pages that do not — which makes
  an ordinary photograph of something that is not a page the expensive input. Neither the
  byte cap nor the pixel cap bounds that: the most expensive legitimate page measured is a
  1.4 MB file. When the bound is reached, the page reports the codes it had already
  decoded and says it stopped early.
- **Progress reporting while a page is worked**, so a slow page is visibly alive.
- **A photographed page corpus** under `benchmarks/page-corpus/`. Every other image here is
  synthetic, and synthetic images cannot catch a decoder that reads a clean rendering perfectly and
  a photograph not at all — which is exactly the failure that prompted the decoder change. Not
  conformance vectors: the suite pins the bytes a decoder must produce from a symbol, never how many
  symbols a detector finds in a photograph.
- **Page images are read in two passes.** The cheap whole-page sweep runs over everything first,
  and the expensive rectify-and-retry stage runs only if the codes collected are not yet enough to
  recover the capsule. On a corpus of twelve photographs of a 48-symbol page the sweep alone
  recovered all 45 readable symbols, and rectification added none at eight times the cost.
- **Every page pass reads each page in its own child process.** A native decoder handed a damaged
  image can corrupt its memory and take the process down with no catchable error, which would
  otherwise discard the frames already recovered from every other page. A page whose child dies is
  retried once in a fresh process, then reported and skipped. The managed/native boundary also pins
  each pixel buffer through the complete read and deterministically disposes native options and
  barcode results.
- An image above the pixel cap is now refused **from its header**, without being decoded, as the
  specification requires. Encoded size does not predict decoded size — a 439 KB file can declare
  400 megapixels — so deciding after the decode meant the allocation the cap exists to prevent had
  already happened. Decoding is also inside the per-page time budget now, rather than before it.
- `THIRD-PARTY-NOTICES` in every release archive, assembled from `third-party/` and from
  the .NET runtime pack the archive was published against. The archives are a single
  self-contained binary, so the terms of everything inside it travel with it.

### Changed

- `--password-stdin` reads strict UTF-8 independently of console code pages. This fixes
  redirected non-ASCII passwords on Windows; NFC password normalization is unchanged.

- The QR decoder is now `ZXingCpp` (the zxing-cpp project's .NET binding), replacing
  `ZXing.Net`. `ZXing.Net` builds its sampling grid from a single alignment pattern and
  read **no** version-40 symbol from a photographed page — not even after the symbol was
  perspective-corrected into a clean square. On twelve photographs of a 48-symbol page it
  recovered 0 frames where the kit now recovers 45. `ZXing.Net` remains in the repository
  only as the image-vector *generator*, which is test tooling and is not shipped.
- **The kit is no longer a single build that runs on every platform .NET runs on.**
  `ZXingCpp` ships native assets for `win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`,
  `osx-x64` and `osx-arm64`. Those are the six platforms the kit publishes; anywhere else
  you must build zxing-cpp yourself, or work from the specification.

### Release record

- `SHA256SUMS` was replaced on 2026-09-25, before the repository was made public. The
  original upload had Windows line endings because the release was assembled on Windows, so
  `sha256sum -c SHA256SUMS` failed on every line. The replacement has the same eight hashes
  with LF endings. No archive, SBOM or evidence file changed, and `tools/build-release.ps1`
  now writes LF on every host.
