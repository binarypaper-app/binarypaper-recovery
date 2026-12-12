// Copyright 2026 BinaryPaper
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace BinaryPaper.Recovery;

public enum PayloadKind
{
    TextNote,
    SingleFile,
    FileTree
}

public sealed record PayloadEntry(string Path, byte[] Bytes);

/// <summary>The validated contents of a payload package.</summary>
/// <param name="Kind">The file selection shape, or TextNote for a note on its own.</param>
/// <param name="DisplayName">The manifest's display name. Untrusted text, never a path.</param>
/// <param name="Entries">The files at their original relative paths, or the note entry for
/// note-only packages. Mixed packages provide their note separately in TextNote.</param>
/// <param name="TextNote">The note if present.</param>
/// <param name="ManifestVersion">The payload manifest version that was read: 1 or 2.</param>
public sealed record RestoredContent(
    PayloadKind Kind,
    string DisplayName,
    IReadOnlyList<PayloadEntry> Entries,
    string? TextNote,
    int ManifestVersion = 1)
{
    /// <summary>
    /// True for a version 2 backup that holds files <b>and</b> a note. A caller that presents only
    /// <see cref="Entries"/> would silently lose the note, so both components must be shown or
    /// saved before a restore is reported as successful.
    /// </summary>
    public bool HasFilesAndNote => Kind != PayloadKind.TextNote && TextNote is not null;

    /// <summary>Opaque, untrusted creation preferences, excluding the length prefix.
    /// Readers can ignore these bytes. Never publish them as a recovered file.</summary>
    public byte[]? CreationSettings { get; init; }
}

/// <summary>
/// The ZIP payload package and its <c>BPMF</c> manifest. SPEC.md section 10.6.
/// </summary>
/// <remarks>
/// <para>These bytes are authenticated by the time they arrive, but authenticated only means some
/// creator produced them — not that the creator was an official one, and not that the person who
/// handed you the pages is the person who made them. Every structural rule is still enforced.</para>
///
/// <para>The path rules here are security requirements, not tidiness. A payload package is a list of
/// attacker-influenced file names that will be written to a filesystem.</para>
/// </remarks>
public static class PayloadPackage
{
    public const string ManifestEntryName = "binarypaper-manifest.bin";
    private const string ManifestMagic = "BPMF";
    private const byte ManifestVersion = 1;

    /// <summary>The highest payload manifest version this reader implements.</summary>
    public const byte HighestManifestVersion = PayloadPackageV2.Version;
    private const ushort StoredMethod = 0;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static RestoredContent Parse(byte[] packageBytes)
    {
        // Stage 10 reads the manifest's magic and version before any version-specific rule, then
        // dispatches. Version 1 keeps its frozen reader below, unchanged, including the order in
        // which it reports a package with several defects; anything this pre-read cannot settle
        // (no single readable manifest, bad magic, version 0) falls through to it as before.
        if (TryPeekManifest(packageBytes, out List<RawZipEntry>? raw, out byte[]? manifest))
        {
            byte version = manifest[4];
            if (version > HighestManifestVersion)
            {
                throw Package(RecoveryErrorCategory.PackageUnsupportedManifestVersion,
                    $"Unsupported manifest version {version}; this tool reads versions 1 to {HighestManifestVersion}.",
                    requiresNewerReader: true);
            }

            if (version == PayloadPackageV2.Version)
            {
                return PayloadPackageV2.Parse(packageBytes, raw, manifest);
            }
        }

        return ParseVersion1(packageBytes);
    }

    /// <summary>
    /// Finds the single manifest entry by its exact name bytes and returns its bytes when they
    /// carry the <c>BPMF</c> magic and a version. Never throws: any doubt leaves the decision to
    /// the version 1 reader, whose behavior is frozen.
    /// </summary>
    private static bool TryPeekManifest(
        byte[] packageBytes,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out List<RawZipEntry>? entries,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out byte[]? manifest)
    {
        entries = null;
        manifest = null;
        try
        {
            List<RawZipEntry> raw = RawZipDirectory.Read(packageBytes);
            byte[] name = Encoding.UTF8.GetBytes(ManifestEntryName);
            List<RawZipEntry> matches = raw.Where(e => e.NameBytes.AsSpan().SequenceEqual(name)).ToList();
            if (matches.Count != 1 || matches[0].Method != StoredMethod)
            {
                return false;
            }

            byte[] bytes = RawZipDirectory.ReadStored(packageBytes, matches[0], ManifestEntryName);
            if (bytes.Length < 5 || !bytes.AsSpan(0, 4).SequenceEqual("BPMF"u8) || bytes[4] <= ManifestVersion)
            {
                return false;
            }

            entries = raw;
            manifest = bytes;
            return true;
        }
        catch (RecoveryException)
        {
            return false;
        }
    }

    private static RestoredContent ParseVersion1(byte[] packageBytes)
    {
        Dictionary<string, ushort> methods = ReadCentralDirectoryMethods(packageBytes);

        using var memory = new MemoryStream(packageBytes, writable: false);
        ZipArchive archive;
        try
        {
            archive = new ZipArchive(memory, ZipArchiveMode.Read, leaveOpen: true, entryNameEncoding: StrictUtf8);
        }
        catch (Exception ex)
        {
            throw Package(RecoveryErrorCategory.PackageMalformed, $"Payload package is not a readable ZIP: {ex.Message}");
        }

        using (archive)
        {
            var entries = new List<PayloadEntry>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            byte[]? manifestBytes = null;
            int manifestCount = 0;

            // ZipArchive reads its central directory lazily, on first access to Entries, so a
            // malformed archive throws here rather than from the constructor. Materialising the
            // list inside a guard is what turns that into a classified rejection instead of an
            // unhandled InvalidDataException escaping the library. Found by fuzzing.
            List<ZipArchiveEntry> archiveEntries;
            try
            {
                archiveEntries = [.. archive.Entries];
            }
            catch (Exception ex)
            {
                throw Package(RecoveryErrorCategory.PackageMalformed,
                    $"Payload package has a malformed ZIP directory: {ex.Message}");
            }

            foreach (ZipArchiveEntry entry in archiveEntries)
            {
                // A trailing separator is how ZIP marks a directory. Skip those rather than treating
                // them as empty files.
                if (entry.FullName.EndsWith('/'))
                {
                    continue;
                }

                string path = ValidatePath(entry.FullName);
                EnsureStored(methods, entry);

                if (!seen.Add(path))
                {
                    // A duplicated manifest gets the more specific category. Both rules apply, but
                    // "there are two manifests" tells the reader something actionable, while
                    // "duplicate entry path" makes them go looking for which entry.
                    throw path == ManifestEntryName
                        ? Package(RecoveryErrorCategory.PackageManifestInvalid,
                            $"Payload package contains more than one {ManifestEntryName}.")
                        : Package(RecoveryErrorCategory.PackageInvalidEntry,
                            $"Payload package declares '{path}' more than once.");
                }

                byte[] bytes = ReadEntry(entry);

                if (path == ManifestEntryName)
                {
                    manifestCount++;
                    manifestBytes = bytes;
                    continue;
                }

                entries.Add(new PayloadEntry(path, bytes));
            }

            if (manifestCount != 1 || manifestBytes is null)
            {
                throw Package(RecoveryErrorCategory.PackageManifestInvalid,
                    $"Payload package must contain exactly one {ManifestEntryName}; found {manifestCount}.");
            }

            (bool isTextNote, string displayName) = ParseManifest(manifestBytes);

            if (entries.Count == 0)
            {
                throw Package(RecoveryErrorCategory.PackageMalformed,
                    "Payload package contains a manifest but no content entries.");
            }

            entries.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));

            if (isTextNote)
            {
                if (entries.Count != 1)
                {
                    throw Package(RecoveryErrorCategory.PackageMalformed,
                        $"A text note must have exactly one content entry; this package has {entries.Count}.");
                }

                string text;
                try
                {
                    text = StrictUtf8.GetString(entries[0].Bytes);
                }
                catch (DecoderFallbackException)
                {
                    throw Package(RecoveryErrorCategory.PackageInvalidEntry,
                        "The text-note entry is not valid UTF-8.");
                }

                return new RestoredContent(PayloadKind.TextNote, displayName, entries, text);
            }

            PayloadKind kind = entries.Count == 1 ? PayloadKind.SingleFile : PayloadKind.FileTree;
            return new RestoredContent(kind, displayName, entries, null);
        }
    }

    private static byte[] ReadEntry(ZipArchiveEntry entry)
    {
        try
        {
            // Opening an entry reads its local file header, which is a second place a malformed
            // archive can throw from the library rather than from our validation.
            using Stream stream = entry.Open();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }
        catch (RecoveryException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw Package(RecoveryErrorCategory.PackageMalformed,
                $"Payload entry '{entry.FullName}' could not be read: {ex.Message}");
        }
    }

    /// <summary>
    /// Validates an entry path and returns it <b>unchanged</b>.
    /// </summary>
    /// <remarks>
    /// Deliberately rejects rather than normalizes. Rewriting a backslash into a separator lets two
    /// distinct declared paths collide, so what should have been a rejection silently becomes a
    /// duplicate that overwrites the first entry.
    /// </remarks>
    internal static string ValidatePath(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            throw Package(RecoveryErrorCategory.PackageInvalidEntry, "A payload entry has an empty path.");
        }

        if (path.Contains('\\'))
        {
            throw Package(RecoveryErrorCategory.PackageInvalidEntry,
                $"Payload entry path '{path}' contains a backslash; paths use '/' only.");
        }

        if (path.StartsWith('/'))
        {
            throw Package(RecoveryErrorCategory.PackageInvalidEntry,
                $"Payload entry path '{path}' is absolute.");
        }

        if (path.Length >= 2 && path[1] == ':')
        {
            throw Package(RecoveryErrorCategory.PackageInvalidEntry,
                $"Payload entry path '{path}' is a drive path.");
        }

        foreach (string segment in path.Split('/'))
        {
            if (segment.Length == 0)
            {
                throw Package(RecoveryErrorCategory.PackageInvalidEntry,
                    $"Payload entry path '{path}' has an empty segment.");
            }

            if (segment is "." or "..")
            {
                throw Package(RecoveryErrorCategory.PackageInvalidEntry,
                    $"Payload entry path '{path}' contains a '{segment}' segment.");
            }
        }

        return path;
    }

    private static void EnsureStored(IReadOnlyDictionary<string, ushort> methods, ZipArchiveEntry entry)
    {
        if (!methods.TryGetValue(entry.FullName, out ushort method))
        {
            throw Package(RecoveryErrorCategory.PackageMalformed,
                $"Payload entry '{entry.FullName}' has no central-directory record.");
        }

        if (method != StoredMethod)
        {
            throw Package(RecoveryErrorCategory.PackageInvalidEntry,
                $"Payload entry '{entry.FullName}' uses compression method {method}. The capsule compresses "
                + "the whole package once with LZMA; per-entry compression is never emitted.");
        }
    }

    /// <summary>
    /// Reads each entry's compression method from the ZIP central directory.
    /// </summary>
    /// <remarks>
    /// <c>ZipArchiveEntry</c> does not expose the method, and inferring it from
    /// <c>CompressedLength == Length</c> is a heuristic rather than a check. A rule published as a
    /// MUST deserves an actual read.
    /// </remarks>
    private static Dictionary<string, ushort> ReadCentralDirectoryMethods(ReadOnlySpan<byte> package)
    {
        const uint EndOfCentralDirectorySignature = 0x06054B50;
        const uint CentralFileHeaderSignature = 0x02014B50;
        const int EndOfCentralDirectoryMinLength = 22;

        var methods = new Dictionary<string, ushort>(StringComparer.Ordinal);

        if (package.Length < EndOfCentralDirectoryMinLength)
        {
            throw Package(RecoveryErrorCategory.PackageMalformed, "Payload package is too short to be a ZIP archive.");
        }

        int eocd = -1;
        int floor = Math.Max(0, package.Length - (EndOfCentralDirectoryMinLength + ushort.MaxValue));
        for (int i = package.Length - EndOfCentralDirectoryMinLength; i >= floor; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(package[i..]) == EndOfCentralDirectorySignature)
            {
                eocd = i;
                break;
            }
        }

        if (eocd < 0)
        {
            throw Package(RecoveryErrorCategory.PackageMalformed,
                "Payload package has no ZIP end-of-central-directory record.");
        }

        ushort entryCount = BinaryPrimitives.ReadUInt16LittleEndian(package[(eocd + 10)..]);
        uint directoryOffset = BinaryPrimitives.ReadUInt32LittleEndian(package[(eocd + 16)..]);
        if (directoryOffset > (uint)package.Length)
        {
            throw Package(RecoveryErrorCategory.PackageMalformed, "ZIP central directory offset is out of range.");
        }

        int position = (int)directoryOffset;
        for (int i = 0; i < entryCount; i++)
        {
            if (position + 46 > package.Length
                || BinaryPrimitives.ReadUInt32LittleEndian(package[position..]) != CentralFileHeaderSignature)
            {
                throw Package(RecoveryErrorCategory.PackageMalformed, "ZIP central directory is malformed.");
            }

            ushort method = BinaryPrimitives.ReadUInt16LittleEndian(package[(position + 10)..]);
            ushort nameLength = BinaryPrimitives.ReadUInt16LittleEndian(package[(position + 28)..]);
            ushort extraLength = BinaryPrimitives.ReadUInt16LittleEndian(package[(position + 30)..]);
            ushort commentLength = BinaryPrimitives.ReadUInt16LittleEndian(package[(position + 32)..]);

            int nameStart = position + 46;
            if (nameStart + nameLength > package.Length)
            {
                throw Package(RecoveryErrorCategory.PackageMalformed, "ZIP central directory entry name is out of range.");
            }

            string name;
            try
            {
                name = StrictUtf8.GetString(package.Slice(nameStart, nameLength));
            }
            catch (DecoderFallbackException)
            {
                throw Package(RecoveryErrorCategory.PackageInvalidEntry,
                    "A payload entry name is not valid UTF-8.");
            }

            methods[name] = method;
            position = nameStart + nameLength + extraLength + commentLength;
        }

        return methods;
    }

    private static (bool IsTextNote, string DisplayName) ParseManifest(byte[] bytes)
    {
        // Magic and version are read before the version-1 length rule, so a later version with a
        // different layout is still recognised as a later version.
        if (bytes.Length < 5)
        {
            throw Package(RecoveryErrorCategory.PackageManifestInvalid,
                $"Manifest is {bytes.Length} bytes; magic and version alone are 5.");
        }

        if (bytes[0] != (byte)'B' || bytes[1] != (byte)'P' || bytes[2] != (byte)'M' || bytes[3] != (byte)'F')
        {
            throw Package(RecoveryErrorCategory.PackageManifestInvalid, $"Manifest magic must be {ManifestMagic}.");
        }

        if (bytes[4] != ManifestVersion)
        {
            // Versions 2 and later are dispatched before this reader runs whenever their manifest
            // can be read on its own. One that reaches here sits in a package the version 1 rules
            // already rejected for something else, or is version 0, which was never written and
            // is plain malformation.
            bool newer = bytes[4] > HighestManifestVersion;
            throw Package(
                newer ? RecoveryErrorCategory.PackageUnsupportedManifestVersion : RecoveryErrorCategory.PackageManifestInvalid,
                $"Unsupported manifest version {bytes[4]}; this tool reads version {ManifestVersion} here.",
                requiresNewerReader: newer);
        }

        if (bytes.Length < 8)
        {
            throw Package(RecoveryErrorCategory.PackageManifestInvalid,
                $"Manifest is {bytes.Length} bytes; the fixed header alone is 8.");
        }

        byte isTextNote = bytes[5];
        if (isTextNote is not (0x00 or 0x01))
        {
            throw Package(RecoveryErrorCategory.PackageManifestInvalid,
                $"Manifest is_text_note must be 0 or 1, was {isTextNote}.");
        }

        ushort nameLength = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(6));
        if (8 + nameLength != bytes.Length)
        {
            throw Package(RecoveryErrorCategory.PackageManifestInvalid,
                $"Manifest declares a {nameLength}-byte display name but the entry is {bytes.Length} bytes.");
        }

        if (nameLength == 0)
        {
            throw Package(RecoveryErrorCategory.PackageManifestInvalid, "Manifest display name is required.");
        }

        string displayName;
        try
        {
            displayName = StrictUtf8.GetString(bytes.AsSpan(8, nameLength));
        }
        catch (DecoderFallbackException)
        {
            throw Package(RecoveryErrorCategory.PackageManifestInvalid,
                "Manifest display name is not valid UTF-8.");
        }

        return (isTextNote == 0x01, displayName);
    }

    private static RecoveryException Package(RecoveryErrorCategory category, string message, bool requiresNewerReader = false) =>
        new(category, RecoveryStage.Package, message, requiresNewerReader);
}
