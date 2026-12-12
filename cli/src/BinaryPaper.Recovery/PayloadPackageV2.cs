// Copyright 2026 BinaryPaper
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Text;

namespace BinaryPaper.Recovery;

/// <summary>
/// Payload manifest version 2: a backup that holds files, a text note, or both.
/// </summary>
/// <remarks>
/// <para>The package is closed: the manifest and its listed components, a root <c>note.txt</c> or one or
/// more user files under the exact prefix <c>files/</c>. Nothing else may appear. Reserved names
/// match by exact UTF-8 bytes, so <c>NOTE.TXT</c> or <c>Files/x</c> are simply entries that are
/// not allowed.</para>
///
/// <para>Validation order is fixed: manifest grammar, then every entry's own rules (name, method,
/// path safety, duplicates, directory entries), then the layout, then the note's UTF-8. An unsafe
/// path is therefore always reported as an invalid entry, never as an unlisted one. A version 2
/// package is never partially read and never downgraded to version 1 rules.</para>
/// </remarks>
internal static class PayloadPackageV2
{
    public const byte Version = 2;
    public const byte ComponentFiles = 0x01;
    public const byte ComponentNote = 0x02;
    public const string NoteEntryName = "note.txt";
    public const string FilesPrefix = "files/";

    private const ushort StoredMethod = 0;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static RestoredContent Parse(byte[] package, List<RawZipEntry> entries, byte[] manifest)
    {
        var (displayName, hasFiles, hasNote, settings) = ParseManifest(manifest);

        // Entry rules, for every entry including the manifest itself.
        var paths = new List<(RawZipEntry Entry, string Path)>(entries.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (RawZipEntry entry in entries)
        {
            string path;
            try
            {
                path = StrictUtf8.GetString(entry.NameBytes);
            }
            catch (DecoderFallbackException)
            {
                throw InvalidEntry("A payload entry name is not valid UTF-8.");
            }

            if (entry.Method != StoredMethod)
            {
                throw InvalidEntry($"Payload entry '{path}' uses compression method {entry.Method}; entries are stored.");
            }

            if (RawZipDirectory.IsEncrypted(entry))
            {
                throw InvalidEntry($"Payload entry '{path}' uses ZIP encryption, which is never written.");
            }

            if (path.EndsWith('/'))
            {
                throw InvalidEntry($"Payload entry '{path}' is a directory entry; version 2 packages list files only.");
            }

            PayloadPackage.ValidatePath(path);

            if (!entry.IsRegular)
            {
                throw InvalidEntry($"Payload entry '{path}' is not a regular file.");
            }

            // With names strictly decoded, ordinal string equality is exact byte equality. Case
            // and normalization variants are distinct entries, never duplicates.
            if (!seen.Add(path))
            {
                throw InvalidEntry($"Payload package declares '{path}' more than once.");
            }

            paths.Add((entry, path));
        }

        // Layout rules.
        RawZipEntry? note = null;
        var files = new List<(RawZipEntry Entry, string Path)>();
        foreach ((RawZipEntry entry, string path) in paths)
        {
            if (path == PayloadPackage.ManifestEntryName)
            {
                continue;
            }

            if (path == NoteEntryName)
            {
                note = entry;
            }
            else if (path.StartsWith(FilesPrefix, StringComparison.Ordinal) && path.Length > FilesPrefix.Length)
            {
                files.Add((entry, PayloadPackage.ValidatePath(path[FilesPrefix.Length..])));
            }
            else
            {
                throw ManifestInvalid(
                    $"Payload entry '{path}' is not part of a version 2 package: only the manifest, "
                    + $"{NoteEntryName} and entries under {FilesPrefix} are allowed.");
            }
        }

        if (hasNote != (note is not null) || hasFiles != (files.Count != 0))
        {
            throw ManifestInvalid("The listed components do not match the package entries.");
        }

        string? text = null;
        if (note is not null)
        {
            byte[] noteBytes = RawZipDirectory.ReadStored(package, note, NoteEntryName);
            try
            {
                text = StrictUtf8.GetString(noteBytes);
            }
            catch (DecoderFallbackException)
            {
                throw InvalidEntry($"The {NoteEntryName} entry is not valid UTF-8.");
            }

            if (!hasFiles)
            {
                return new RestoredContent(PayloadKind.TextNote, displayName,
                    [new PayloadEntry(NoteEntryName, noteBytes)], text, Version) { CreationSettings = settings };
            }
        }

        var restored = new List<PayloadEntry>(files.Count);
        foreach ((RawZipEntry entry, string relative) in files)
        {
            restored.Add(new PayloadEntry(relative, RawZipDirectory.ReadStored(package, entry, FilesPrefix + relative)));
        }

        // UTF-8 byte order, which is not the UTF-16 order string.CompareOrdinal gives once
        // supplementary characters are involved.
        restored.Sort((a, b) => Encoding.UTF8.GetBytes(a.Path).AsSpan().SequenceCompareTo(Encoding.UTF8.GetBytes(b.Path)));

        PayloadKind kind = restored.Count == 1 && !restored[0].Path.Contains('/')
            ? PayloadKind.SingleFile
            : PayloadKind.FileTree;

        return new RestoredContent(kind, displayName, restored, text, Version) { CreationSettings = settings };
    }

    /// <summary>Validates the version 2 manifest grammar including the outer boundary of any optional record.</summary>
    private static (string Name, bool Files, bool Note, byte[]? Settings) ParseManifest(byte[] bytes)
    {
        // magic(4) version(1) component_count(1) types(count) display_name_len(2) display_name
        const int CountOffset = 5;
        if (bytes.Length < CountOffset + 1)
        {
            throw ManifestInvalid("Version 2 manifest is truncated before component_count.");
        }

        int count = bytes[CountOffset];
        if (count is < 1 or > 2)
        {
            throw ManifestInvalid($"Version 2 manifest component_count must be 1 or 2, was {count}.");
        }

        int typesOffset = CountOffset + 1;
        int lengthOffset = typesOffset + count;
        if (bytes.Length < lengthOffset + 2)
        {
            throw ManifestInvalid("Version 2 manifest is truncated inside its component list.");
        }

        ReadOnlySpan<byte> types = bytes.AsSpan(typesOffset, count);
        if (types is not ([ComponentFiles] or [ComponentNote] or [ComponentFiles, ComponentNote]))
        {
            throw ManifestInvalid("Version 2 manifest components must be 01, 02 or 01 02.");
        }

        ushort nameLength = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(lengthOffset));
        int nameOffset = lengthOffset + 2;
        if (nameLength == 0)
        {
            throw ManifestInvalid("Manifest display name is required.");
        }

        if (nameOffset + nameLength > bytes.Length)
        {
            throw ManifestInvalid(
                $"Manifest declares a {nameLength}-byte display name but {bytes.Length - nameOffset} bytes follow.");
        }

        string displayName;
        try
        {
            displayName = StrictUtf8.GetString(bytes.AsSpan(nameOffset, nameLength));
        }
        catch (DecoderFallbackException)
        {
            throw ManifestInvalid("Manifest display name is not valid UTF-8.");
        }

        // .NET's white-space test is exactly the Unicode White_Space property.
        if (string.IsNullOrWhiteSpace(displayName))
        {
            throw ManifestInvalid("Manifest display name is whitespace only.");
        }

        ReadOnlySpan<byte> tail = bytes.AsSpan(nameOffset + nameLength);
        byte[]? settings = null;
        if (!tail.IsEmpty)
        {
            if (tail.Length is < 3 or > 258 || BinaryPrimitives.ReadUInt16BigEndian(tail) != tail.Length - 2)
            {
                throw ManifestInvalid("Invalid creation settings length.");
            }

            // Unknown schemas and values cannot interfere with content recovery.
            settings = tail[2..].ToArray();
        }

        return (displayName, types[0] == ComponentFiles, types[^1] == ComponentNote, settings);
    }

    private static RecoveryException ManifestInvalid(string message) =>
        new(RecoveryErrorCategory.PackageManifestInvalid, RecoveryStage.Package, message);

    private static RecoveryException InvalidEntry(string message) =>
        new(RecoveryErrorCategory.PackageInvalidEntry, RecoveryStage.Package, message);
}
