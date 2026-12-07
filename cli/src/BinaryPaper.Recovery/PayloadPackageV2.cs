// Copyright 2026 BinaryPaper
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Text;

namespace BinaryPaper.Recovery;

/// <summary>
/// Payload manifest version 2: a backup that holds files <b>and</b> one text note.
/// </summary>
/// <remarks>
/// <para>The package is closed: the manifest, exactly one <c>note.txt</c> at the root, and one or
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
        string displayName = ParseManifest(manifest);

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
                files.Add((entry, path[FilesPrefix.Length..]));
            }
            else
            {
                throw ManifestInvalid(
                    $"Payload entry '{path}' is not part of a version 2 package: only the manifest, "
                    + $"{NoteEntryName} and entries under {FilesPrefix} are allowed.");
            }
        }

        if (note is null)
        {
            throw ManifestInvalid($"The manifest lists a note, but the package has no {NoteEntryName}.");
        }

        if (files.Count == 0)
        {
            throw ManifestInvalid($"The manifest lists files, but the package has no entry under {FilesPrefix}.");
        }

        byte[] noteBytes = RawZipDirectory.ReadStored(package, note, NoteEntryName);
        string text;
        try
        {
            text = StrictUtf8.GetString(noteBytes);
        }
        catch (DecoderFallbackException)
        {
            throw InvalidEntry($"The {NoteEntryName} entry is not valid UTF-8.");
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

        return new RestoredContent(kind, displayName, restored, text, Version);
    }

    /// <summary>Validates the version 2 manifest grammar and returns its display name.</summary>
    private static string ParseManifest(byte[] bytes)
    {
        // magic(4) version(1) component_count(1) types(count) display_name_len(2) display_name
        const int CountOffset = 5;
        if (bytes.Length < CountOffset + 1)
        {
            throw ManifestInvalid("Version 2 manifest is truncated before component_count.");
        }

        int count = bytes[CountOffset];
        if (count != 2)
        {
            throw ManifestInvalid($"Version 2 manifest component_count must be 2, was {count}.");
        }

        int typesOffset = CountOffset + 1;
        int lengthOffset = typesOffset + count;
        if (bytes.Length < lengthOffset + 2)
        {
            throw ManifestInvalid("Version 2 manifest is truncated inside its component list.");
        }

        byte first = bytes[typesOffset];
        byte second = bytes[typesOffset + 1];
        if (first != ComponentFiles || second != ComponentNote)
        {
            throw ManifestInvalid(
                $"Version 2 manifest components must be 01 02 (files, note) in ascending order; were "
                + $"{first:x2} {second:x2}.");
        }

        ushort nameLength = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(lengthOffset));
        int nameOffset = lengthOffset + 2;
        if (nameLength == 0)
        {
            throw ManifestInvalid("Manifest display name is required.");
        }

        if (nameOffset + nameLength != bytes.Length)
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

        return displayName;
    }

    private static RecoveryException ManifestInvalid(string message) =>
        new(RecoveryErrorCategory.PackageManifestInvalid, RecoveryStage.Package, message);

    private static RecoveryException InvalidEntry(string message) =>
        new(RecoveryErrorCategory.PackageInvalidEntry, RecoveryStage.Package, message);
}
