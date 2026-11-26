# Errata — Capsule Protocol 1.0

Corrections to [SPEC.md](SPEC.md) for capsule wire version 1.0.

## Scope of this file

An **erratum** clarifies prose without changing behavior. It records where the text
was ambiguous, wrong about itself, or misleading, and states what it should have said.

An erratum **never**:

- changes whether an input is accepted or rejected;
- changes the bytes recovered from an input;
- reinterprets an identifier; or
- changes a mandatory recovery algorithm.

Any of those requires a **new protocol version**, not an entry here. The single
exception is explicitly rejecting input that was already invalid under the published
rules, which is a security clarification and is recorded here as such.

If you believe you have found a defect, see
[CONTRIBUTING.md](../../CONTRIBUTING.md#reporting-a-specification-defect). Ambiguities
are resolved by maintainers, not by whichever implementation shipped first.

## Format of an entry

```text
### E-1.0-NNN — short title

Reported:   YYYY-MM-DD
Applies to: the release tags affected
Class:      clarification | security clarification
Section:    the section of SPEC.md

**Text as published.** What the document said.

**Problem.** Why it was ambiguous, wrong, or misleading.

**Corrected reading.** What it means, normatively.

**Implementation impact.** What a conforming implementation must do differently, if
anything. Usually "none — conforming implementations already behave this way."
```

## Entries

The text was frozen at the `recovery-kit-v1.0.0` tag; from that point a defect is
recorded here rather than being corrected in [SPEC.md](SPEC.md) directly.

### E-1.0-001 — padding content is not constrained

Reported:   2026-11-26
Applies to: `recovery-kit-v1.0.0`, `recovery-kit-v1.0.1`
Class:      clarification
Section:    2, 3, and 8.1

**Text as published.** The stored payload is "zero-padded to `K × S`". Section 8.1
shows `0x00` fill and says that bytes after `preamble + body` up to `K × S` "are zero
padding and MUST be discarded".

**Problem.** The wording describes what early writers put in these bytes as if it were
a property a reader could rely on. No validation rule inspects them, and recovery does
not depend on their values.

**Corrected reading.** Bytes after `preamble + body` up to `K × S` are padding. Their
values are unspecified: a reader MUST discard them and MUST NOT reject a capsule
because of what they contain. As writer behavior, a creator SHOULD fill them from a
cryptographically secure random generator, so that a long constant run does not print
as a conspicuously patterned QR code. Zero-filled capsules remain valid. In either
case the padding is part of the source symbols, so repair symbols are computed over
the bytes actually written. It is covered by neither the AES-GCM tag nor the
plaintext digest.

**Implementation impact.** None — conforming implementations already discard these
bytes without inspecting them.
