// Copyright 2026 BinaryPaper
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace BinaryPaper.Recovery.Tests;

/// <summary>
/// Every payload manifest version 2 package vector (Vectors/bpmf-v2), plus what the CLI writes for
/// a backup that holds files and a note.
/// </summary>
public sealed class BpmfV2VectorTests
{
    private static readonly string Root = Path.Combine(AppContext.BaseDirectory, "Vectors", "bpmf-v2");

    private static readonly Lazy<JsonDocument> Suite =
        new(() => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Root, "vectors.json"))));

    public static TheoryData<string> PositiveIds() => Ids("positive");

    public static TheoryData<string> NegativeIds() => Ids("negative");

    public static TheoryData<string> EncodingIds()
    {
        var data = new TheoryData<string>();
        foreach (JsonElement encoding in Suite.Value.RootElement.GetProperty("manifestEncodings").EnumerateArray())
        {
            data.Add(encoding.GetProperty("id").GetString()!);
        }

        return data;
    }

    [Fact]
    public void BoundedSettingsNeverBecomeContentOrPreventRecovery()
    {
        using var suite = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Root, "portable.json")));
        Assert.Equal(19, suite.RootElement.GetArrayLength());
        foreach (JsonElement row in suite.RootElement.EnumerateArray())
        {
            byte[] package = row.GetProperty("zipBase64").GetBytesFromBase64();
            if (!row.GetProperty("valid").GetBoolean())
            {
                var error = Assert.Throws<RecoveryException>(() => PayloadPackage.Parse(package));
                Assert.Equal("package.manifest-invalid", error.CategoryName);
                continue;
            }

            var content = PayloadPackage.Parse(package);
            bool files = row.GetProperty("files").GetBoolean();
            bool note = row.GetProperty("note").GetBoolean();
            Assert.Equal(2, content.ManifestVersion);
            Assert.Equal(files && note, content.HasFilesAndNote);
            Assert.Equal(files ? PayloadKind.SingleFile : PayloadKind.TextNote, content.Kind);
            Assert.Equal(files ? "report.txt" : "note.txt", content.DisplayName);
            Assert.Equal(note ? "Recovery codes:\n1234-5678\n" : null, content.TextNote);
            Assert.Equal(content.DisplayName, Assert.Single(content.Entries).Path);
            Assert.Equal(row.GetProperty("settingsHex").GetString(),
                Convert.ToHexString(content.CreationSettings ?? []).ToLowerInvariant());

            string output = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            try
            {
                PublishedOutput published = OutputPublisher.Publish(content, output, overwrite: false);
                Assert.Equal(files && note ? 3 : 2, published.Files.Count);
                Assert.Contains("RECOVERED.txt", published.Files);
                if (files)
                {
                    Assert.Equal("Quarterly report\n", File.ReadAllText(Path.Combine(output,
                        note ? "files/report.txt" : "report.txt")));
                }

                if (note)
                {
                    Assert.Equal(content.TextNote, File.ReadAllText(Path.Combine(output, "note.txt")));
                }
            }
            finally
            {
                if (Directory.Exists(output))
                {
                    Directory.Delete(output, recursive: true);
                }
            }
        }
    }

    [Fact]
    public void TheSuiteHasEveryVector()
    {
        // 6 positive and 36 negative packages. A vector that silently disappears from the copy is
        // a vector nobody runs.
        Assert.Equal(6, Ids("positive").Count);
        Assert.Equal(36, Ids("negative").Count);
    }

    [Theory]
    [MemberData(nameof(PositiveIds))]
    public void PositiveVectorRestoresTheNoteAndTheFiles(string id)
    {
        JsonElement vector = Find("positive", id);
        JsonElement expect = vector.GetProperty("expect");

        RestoredContent content = PayloadPackage.Parse(Load(vector));

        Assert.Equal(2, expect.GetProperty("manifestVersion").GetInt32());
        Assert.Equal(2, content.ManifestVersion);
        Assert.True(content.HasFilesAndNote);
        Assert.Equal(expect.GetProperty("displayName").GetString(), content.DisplayName);

        JsonElement note = expect.GetProperty("note");
        Assert.Equal(note.GetProperty("text").GetString(), content.TextNote);
        Assert.Equal(note.GetProperty("sha256").GetString(), Sha256(Encoding.UTF8.GetBytes(content.TextNote!)));

        JsonElement files = expect.GetProperty("files");
        string expectedKind = files.GetProperty("kind").GetString()!;
        Assert.Equal(expectedKind, content.Kind switch
        {
            PayloadKind.SingleFile => "single-file",
            PayloadKind.FileTree => "file-tree",
            _ => content.Kind.ToString()
        });

        JsonElement[] expectedEntries = [.. files.GetProperty("entries").EnumerateArray()];
        Assert.Equal(expectedEntries.Length, content.Entries.Count);
        for (int i = 0; i < expectedEntries.Length; i++)
        {
            Assert.Equal(expectedEntries[i].GetProperty("path").GetString(), content.Entries[i].Path);
            Assert.Equal(expectedEntries[i].GetProperty("length").GetInt32(), content.Entries[i].Bytes.Length);
            Assert.Equal(expectedEntries[i].GetProperty("sha256").GetString(), Sha256(content.Entries[i].Bytes));
        }
    }

    [Theory]
    [MemberData(nameof(NegativeIds))]
    public void NegativeVectorFailsWithItsCategory(string id)
    {
        JsonElement vector = Find("negative", id);
        string category = vector.GetProperty("expect").GetProperty("category").GetString()!;

        RecoveryException ex = Assert.Throws<RecoveryException>(() => PayloadPackage.Parse(Load(vector)));

        Assert.Equal(category, ex.CategoryName);
        Assert.Equal(RecoveryStage.Package, ex.Stage);
        Assert.Equal(category == "package.unsupported-manifest-version", ex.RequiresNewerReader);
    }

    [Theory]
    [MemberData(nameof(EncodingIds))]
    public void ExactManifestEncodingIsRead(string id)
    {
        JsonElement encoding = Suite.Value.RootElement.GetProperty("manifestEncodings").EnumerateArray()
            .Single(e => e.GetProperty("id").GetString() == id);
        byte[] manifest = Convert.FromHexString(encoding.GetProperty("hex").GetString()!);

        RestoredContent content = PayloadPackage.Parse(Package(manifest,
            ("files/a.txt", "a"u8.ToArray()), ("note.txt", "n"u8.ToArray())));

        Assert.Equal(encoding.GetProperty("displayName").GetString(), content.DisplayName);
    }

    [Fact]
    public void UnsupportedVersionHasItsOwnNameAndThePackageExitCode()
    {
        Assert.Equal("package.unsupported-manifest-version",
            RecoveryErrors.Name(RecoveryErrorCategory.PackageUnsupportedManifestVersion));
        Assert.Equal(RecoveryErrors.ExitCode(RecoveryErrorCategory.PackageManifestInvalid),
            RecoveryErrors.ExitCode(RecoveryErrorCategory.PackageUnsupportedManifestVersion));
    }

    [Fact]
    public void CorruptedEntryBytesAreMalformedNotRestored()
    {
        byte[] package = Load(Find("positive", "single-file"));
        int at = IndexOf(package, "Recovery codes"u8);
        package[at] ^= 0x20;

        RecoveryException ex = Assert.Throws<RecoveryException>(() => PayloadPackage.Parse(package));
        Assert.Equal("package.malformed", ex.CategoryName);
    }

    [Fact]
    public void ANonRegularEntryIsInvalid()
    {
        byte[] package = Package(Manifest("bundle"), ("files/link", "target"u8.ToArray()), ("note.txt", "n"u8.ToArray()));
        SetUnixMode(package, "files/link", 0xA1FF); // a symbolic link

        RecoveryException ex = Assert.Throws<RecoveryException>(() => PayloadPackage.Parse(package));
        Assert.Equal("package.invalid-entry", ex.CategoryName);
    }

    [Theory]
    [MemberData(nameof(PositiveIds))]
    public void PublishWritesTheNoteAndEveryFile(string id)
    {
        JsonElement vector = Find("positive", id);
        RestoredContent content = PayloadPackage.Parse(Load(vector));
        string output = Path.Combine(Path.GetTempPath(), "bpmf-v2-" + Guid.NewGuid().ToString("n"));

        try
        {
            PublishedOutput published = OutputPublisher.Publish(content, output, overwrite: false);

            Assert.Equal(content.TextNote, File.ReadAllText(Path.Combine(output, "note.txt"), Encoding.UTF8));
            Assert.Contains("note.txt", published.Files);
            Assert.Contains("RECOVERED.txt", published.Files);

            // Every file of the backup is on disk with its own bytes, under files/. Where the file
            // system folds two names into one, the second is renamed, never overwritten.
            var renames = published.RenamedEntries.ToDictionary(r => r.Original, r => r.Written);
            foreach (PayloadEntry entry in content.Entries)
            {
                string declared = "files/" + entry.Path;
                string written = renames.GetValueOrDefault(declared, declared);
                Assert.Equal(entry.Bytes, File.ReadAllBytes(Path.Combine(output, written)));
            }

            Assert.Equal(content.Entries.Count + 2, published.Files.Count);
            Assert.Equal(published.Files.Count, published.Files.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        }
        finally
        {
            if (Directory.Exists(output))
            {
                Directory.Delete(output, recursive: true);
            }
        }
    }

    [Fact]
    public void ClashingNamesAreSuffixedBeforeTheExtension()
    {
        RestoredContent content = PayloadPackage.Parse(Load(Find("positive", "name-variants")));
        string output = Path.Combine(Path.GetTempPath(), "bpmf-v2-" + Guid.NewGuid().ToString("n"));

        try
        {
            PublishedOutput published = OutputPublisher.Publish(content, output, overwrite: false);

            // README.txt sorts before Readme.txt by UTF-8 bytes; the composed and decomposed
            // naïve.txt are one name after NFC. Both pairs clash on every platform's plan, so the
            // output is the same wherever the CLI runs.
            Assert.Contains(new RenamedOutput("files/Readme.txt", "files/Readme (2).txt"), published.RenamedEntries);
            Assert.Equal(2, published.RenamedEntries.Count);
            Assert.All(published.RenamedEntries, r => Assert.EndsWith(" (2).txt", r.Written));
        }
        finally
        {
            if (Directory.Exists(output))
            {
                Directory.Delete(output, recursive: true);
            }
        }
    }

    [Fact]
    public void AVersionOneBackupIsWrittenAsBefore()
    {
        byte[] manifest = new byte[8 + 6];
        "BPMF"u8.CopyTo(manifest);
        manifest[4] = 1;
        BinaryPrimitives.WriteUInt16BigEndian(manifest.AsSpan(6), 6);
        "bundle"u8.CopyTo(manifest.AsSpan(8));
        RestoredContent content = PayloadPackage.Parse(Package(manifest,
            ("a.txt", "a"u8.ToArray()), ("dir/b.txt", "b"u8.ToArray())));
        string output = Path.Combine(Path.GetTempPath(), "bpmf-v1-" + Guid.NewGuid().ToString("n"));

        try
        {
            Assert.Equal(1, content.ManifestVersion);
            Assert.False(content.HasFilesAndNote);

            PublishedOutput published = OutputPublisher.Publish(content, output, overwrite: false);

            Assert.Equal(["a.txt", "dir/b.txt", "RECOVERED.txt"], published.Files);
            Assert.Empty(published.RenamedEntries);
        }
        finally
        {
            if (Directory.Exists(output))
            {
                Directory.Delete(output, recursive: true);
            }
        }
    }

    // ------------------------------------------------------------------ helpers

    private static TheoryData<string> Ids(string kind)
    {
        var data = new TheoryData<string>();
        foreach (JsonElement vector in Suite.Value.RootElement.GetProperty(kind).EnumerateArray())
        {
            data.Add(vector.GetProperty("id").GetString()!);
        }

        return data;
    }

    private static JsonElement Find(string kind, string id) =>
        Suite.Value.RootElement.GetProperty(kind).EnumerateArray().Single(v => v.GetProperty("id").GetString() == id);

    private static byte[] Load(JsonElement vector)
    {
        byte[] bytes = File.ReadAllBytes(Path.Combine(Root, vector.GetProperty("path").GetString()!));
        Assert.Equal(vector.GetProperty("length").GetInt32(), bytes.Length);
        Assert.Equal(vector.GetProperty("sha256").GetString(), Sha256(bytes));
        return bytes;
    }

    private static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static byte[] Manifest(string displayName)
    {
        byte[] name = Encoding.UTF8.GetBytes(displayName);
        byte[] manifest = new byte[10 + name.Length];
        "BPMF"u8.CopyTo(manifest);
        manifest[4] = 2;
        manifest[5] = 2;
        manifest[6] = 1;
        manifest[7] = 2;
        BinaryPrimitives.WriteUInt16BigEndian(manifest.AsSpan(8), (ushort)name.Length);
        name.CopyTo(manifest, 10);
        return manifest;
    }

    private static byte[] Package(byte[] manifest, params (string Path, byte[] Bytes)[] entries)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8))
        {
            Add(zip, PayloadPackage.ManifestEntryName, manifest);
            foreach ((string path, byte[] bytes) in entries)
            {
                Add(zip, path, bytes);
            }
        }

        return memory.ToArray();
    }

    private static void Add(ZipArchive zip, string path, byte[] bytes)
    {
        ZipArchiveEntry entry = zip.CreateEntry(path, CompressionLevel.NoCompression);
        using Stream stream = entry.Open();
        stream.Write(bytes);
    }

    /// <summary>Marks a central-directory record as made on Unix with the given mode bits.</summary>
    private static void SetUnixMode(byte[] package, string name, ushort mode)
    {
        byte[] nameBytes = Encoding.UTF8.GetBytes(name);
        for (int i = 0; i + 46 <= package.Length; i++)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(package.AsSpan(i)) == 0x02014B50
                && package.AsSpan(i + 46).StartsWith(nameBytes)
                && BinaryPrimitives.ReadUInt16LittleEndian(package.AsSpan(i + 28)) == nameBytes.Length)
            {
                package[i + 5] = 3; // version made by: Unix
                BinaryPrimitives.WriteUInt32LittleEndian(package.AsSpan(i + 38), (uint)mode << 16);
                return;
            }
        }

        throw new InvalidOperationException($"No central-directory record for {name}.");
    }

    private static int IndexOf(byte[] haystack, ReadOnlySpan<byte> needle)
    {
        int at = haystack.AsSpan().IndexOf(needle);
        Assert.True(at >= 0);
        return at;
    }
}
