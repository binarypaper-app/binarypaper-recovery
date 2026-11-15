// Copyright 2026 BinaryPaper
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Xunit;

namespace BinaryPaper.Recovery.Tests;

/// <summary>
/// The <see cref="RecoveryException.RequiresNewerReader"/> qualifier: a backup made by a newer
/// writer must be told apart from a damaged or malformed one, without changing any stable category.
/// </summary>
public sealed class NewerReaderTests
{
    [Theory]
    [InlineData(2, 0, true)]  // a future major
    [InlineData(1, 1, true)]  // a future minor
    [InlineData(0, 5, false)] // the pre-stable predecessor: no newer reader helps
    [InlineData(0, 0, false)]
    public void FrameVersionQualifiesOnlyLaterVersions(byte major, byte minor, bool newer)
    {
        byte[] frame = BuildFrame();
        frame[4] = major;
        frame[5] = minor;

        RecoveryException ex = Assert.Throws<RecoveryException>(() => CapsuleFrame.Decode(WithDigest(frame)));
        Assert.Equal(RecoveryErrorCategory.FrameUnsupportedVersion, ex.Category);
        Assert.Equal(newer, ex.RequiresNewerReader);
    }

    [Fact]
    public void UnregisteredErasureAlgorithmNeedsANewerReader()
    {
        byte[] frame = BuildFrame();
        frame[6] = 3;

        RecoveryException ex = Assert.Throws<RecoveryException>(() => CapsuleFrame.Decode(WithDigest(frame)));
        Assert.Equal(RecoveryErrorCategory.FrameUnsupportedAlgorithm, ex.Category);
        Assert.True(ex.RequiresNewerReader);
    }

    [Fact]
    public void IngestCarriesTheQualifierOnRejectedFrames()
    {
        byte[] frame = BuildFrame();
        frame[4] = 2;

        FrameIngestResult ingest = CapsuleRecovery.Ingest([("page-1", WithDigest(frame))]);

        RejectedFrame rejected = Assert.Single(ingest.Rejected);
        Assert.Equal("frame.unsupported-version", rejected.Category);
        Assert.True(rejected.RequiresNewerReader);
    }

    [Theory]
    [InlineData(4, 0, 0)] // aead_alg
    [InlineData(0, 2, 0)] // kdf_alg
    [InlineData(0, 0, 7)] // compression_alg
    public void UnregisteredPreambleIdentifierNeedsANewerReader(byte aead, byte kdf, byte compression)
    {
        byte[] stored = BuildPlaintextPreamble();
        stored[4] = aead;
        stored[5] = kdf;
        stored[6] = compression;

        RecoveryException ex = Assert.Throws<RecoveryException>(() => CapsulePreamble.Decode(stored));
        Assert.Equal(RecoveryErrorCategory.PreambleInvalidAlgorithm, ex.Category);
        Assert.True(ex.RequiresNewerReader);
    }

    [Fact]
    public void KnownIdentifiersInAnIllegalCombinationAreMalformedOnly()
    {
        byte[] stored = BuildPlaintextPreamble();
        stored[5] = CapsulePreamble.KdfArgon2id; // plaintext must declare kdf_alg = 0

        RecoveryException ex = Assert.Throws<RecoveryException>(() => CapsulePreamble.Decode(stored));
        Assert.Equal(RecoveryErrorCategory.PreambleInvalidAlgorithm, ex.Category);
        Assert.False(ex.RequiresNewerReader);
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(255, true)]
    [InlineData(0, false)]
    public void ManifestVersionQualifiesOnlyLaterVersions(byte version, bool newer)
    {
        RecoveryException ex = Assert.Throws<RecoveryException>(
            () => PayloadPackage.Parse(BuildPackage(Manifest(version), ("note.txt", "hi"u8.ToArray()))));
        Assert.Equal(RecoveryErrorCategory.PackageManifestInvalid, ex.Category);
        Assert.Equal(newer, ex.RequiresNewerReader);
    }

    [Fact]
    public void ALaterManifestWithAShorterLayoutIsStillALaterVersion()
    {
        // A later version need not keep the version-1 fixed header; magic + version must suffice.
        byte[] manifest = [(byte)'B', (byte)'P', (byte)'M', (byte)'F', 2];

        RecoveryException ex = Assert.Throws<RecoveryException>(
            () => PayloadPackage.Parse(BuildPackage(manifest, ("files/a.txt", "a"u8.ToArray()))));
        Assert.True(ex.RequiresNewerReader);
    }

    [Fact]
    public void ManifestVersionOneStillParses()
    {
        RestoredContent content = PayloadPackage.Parse(BuildPackage(Manifest(1), ("a.txt", "a"u8.ToArray())));
        Assert.Equal(PayloadKind.SingleFile, content.Kind);
    }

    // ------------------------------------------------------------------ builders

    private static byte[] Manifest(byte version)
    {
        byte[] name = "backup"u8.ToArray();
        byte[] manifest = new byte[8 + name.Length];
        Encoding.ASCII.GetBytes("BPMF").CopyTo(manifest, 0);
        manifest[4] = version;
        manifest[5] = 0;
        BinaryPrimitives.WriteUInt16BigEndian(manifest.AsSpan(6), (ushort)name.Length);
        name.CopyTo(manifest, 8);
        return manifest;
    }

    private static byte[] BuildPackage(byte[] manifest, params (string Path, byte[] Bytes)[] entries)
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

    private static byte[] BuildFrame()
    {
        const ushort symbolLen = 8;
        byte[] frame = new byte[CapsuleFrame.FixedOverhead + symbolLen];
        Encoding.ASCII.GetBytes(CapsuleFrame.Magic).CopyTo(frame, 0);
        frame[4] = CapsuleFrame.SupportedFormatMajor;
        frame[5] = CapsuleFrame.SupportedFormatMinor;
        frame[6] = CapsuleFrame.ErasureAlgReedSolomon;
        frame[7] = 0x01;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(11), 2);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(13), 1);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(15), symbolLen);
        return WithDigest(frame);
    }

    private static byte[] WithDigest(byte[] frame)
    {
        byte[] copy = (byte[])frame.Clone();
        Crc32C.ComputeBytes(copy.AsSpan(0, copy.Length - CapsuleFrame.DigestLength))
            .CopyTo(copy.AsSpan(copy.Length - CapsuleFrame.DigestLength));
        return copy;
    }

    private static byte[] BuildPlaintextPreamble()
    {
        byte[] stored = new byte[256];
        Encoding.ASCII.GetBytes("BPCP").CopyTo(stored, 0);
        BinaryPrimitives.WriteUInt64BigEndian(stored.AsSpan(23), 16);
        return stored;
    }
}
