// Copyright 2026 BinaryPaper
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;

namespace BinaryPaper.Recovery;

/// <summary>One central-directory record, with its name as raw bytes.</summary>
internal sealed record RawZipEntry(
    byte[] NameBytes,
    ushort VersionMadeBy,
    ushort Flags,
    ushort Method,
    uint Crc32,
    uint CompressedSize,
    uint UncompressedSize,
    uint ExternalAttributes,
    uint LocalHeaderOffset)
{
    /// <summary>
    /// False for an entry a ZIP tool would extract as something other than a regular file: a
    /// symbolic link, device or socket recorded in Unix mode bits, or a DOS directory attribute.
    /// </summary>
    public bool IsRegular
    {
        get
        {
            const int HostUnix = 3;
            const uint DosDirectory = 0x10;

            if ((ExternalAttributes & DosDirectory) != 0)
            {
                return false;
            }

            if (VersionMadeBy >> 8 == HostUnix)
            {
                uint type = (ExternalAttributes >> 16) & 0xF000;
                return type is 0 or 0x8000;
            }

            return true;
        }
    }
}

/// <summary>
/// Reads a ZIP central directory without a ZIP library, keeping entry names as the bytes the
/// archive declares.
/// </summary>
/// <remarks>
/// <para>Library readers are convenient but lossy for validation: some rewrite <c>\</c> to
/// <c>/</c>, and some collapse entries with the same name. Both hide exactly the defects a strict
/// layout must reject, so the layout is judged on the raw records instead.</para>
///
/// <para>Every offset is bounds-checked. A malformed archive is <c>package.malformed</c>; nothing
/// here may throw anything else.</para>
/// </remarks>
internal static class RawZipDirectory
{
    private const uint EndOfCentralDirectorySignature = 0x06054B50;
    private const uint CentralFileHeaderSignature = 0x02014B50;
    private const uint LocalFileHeaderSignature = 0x04034B50;
    private const int EndOfCentralDirectoryLength = 22;
    private const int CentralFileHeaderLength = 46;
    private const int LocalFileHeaderLength = 30;
    private const ushort EncryptedFlag = 0x0001;

    public static List<RawZipEntry> Read(byte[] package)
    {
        ReadOnlySpan<byte> span = package;
        if (span.Length < EndOfCentralDirectoryLength)
        {
            throw Malformed("Payload package is too short to be a ZIP archive.");
        }

        int eocd = -1;
        int floor = Math.Max(0, span.Length - (EndOfCentralDirectoryLength + ushort.MaxValue));
        for (int i = span.Length - EndOfCentralDirectoryLength; i >= floor; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(span[i..]) == EndOfCentralDirectorySignature)
            {
                eocd = i;
                break;
            }
        }

        if (eocd < 0)
        {
            throw Malformed("Payload package has no ZIP end-of-central-directory record.");
        }

        ushort disk = BinaryPrimitives.ReadUInt16LittleEndian(span[(eocd + 4)..]);
        ushort directoryDisk = BinaryPrimitives.ReadUInt16LittleEndian(span[(eocd + 6)..]);
        ushort entriesOnDisk = BinaryPrimitives.ReadUInt16LittleEndian(span[(eocd + 8)..]);
        ushort entryCount = BinaryPrimitives.ReadUInt16LittleEndian(span[(eocd + 10)..]);
        uint directorySize = BinaryPrimitives.ReadUInt32LittleEndian(span[(eocd + 12)..]);
        uint directoryOffset = BinaryPrimitives.ReadUInt32LittleEndian(span[(eocd + 16)..]);

        if (disk != 0 || directoryDisk != 0 || entriesOnDisk != entryCount)
        {
            throw Malformed("Payload package is a multi-disk ZIP archive.");
        }

        if (entryCount == ushort.MaxValue || directorySize == uint.MaxValue || directoryOffset == uint.MaxValue)
        {
            throw Malformed("Payload package uses ZIP64 records, which are never written.");
        }

        if ((ulong)directoryOffset + directorySize > (ulong)eocd)
        {
            throw Malformed("ZIP central directory is out of range.");
        }

        var entries = new List<RawZipEntry>(entryCount);
        int position = (int)directoryOffset;
        int end = (int)(directoryOffset + directorySize);
        for (int i = 0; i < entryCount; i++)
        {
            if (position + CentralFileHeaderLength > end
                || BinaryPrimitives.ReadUInt32LittleEndian(span[position..]) != CentralFileHeaderSignature)
            {
                throw Malformed("ZIP central directory is malformed.");
            }

            ushort versionMadeBy = BinaryPrimitives.ReadUInt16LittleEndian(span[(position + 4)..]);
            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(span[(position + 8)..]);
            ushort method = BinaryPrimitives.ReadUInt16LittleEndian(span[(position + 10)..]);
            uint crc = BinaryPrimitives.ReadUInt32LittleEndian(span[(position + 16)..]);
            uint compressedSize = BinaryPrimitives.ReadUInt32LittleEndian(span[(position + 20)..]);
            uint uncompressedSize = BinaryPrimitives.ReadUInt32LittleEndian(span[(position + 24)..]);
            ushort nameLength = BinaryPrimitives.ReadUInt16LittleEndian(span[(position + 28)..]);
            ushort extraLength = BinaryPrimitives.ReadUInt16LittleEndian(span[(position + 30)..]);
            ushort commentLength = BinaryPrimitives.ReadUInt16LittleEndian(span[(position + 32)..]);
            ushort startDisk = BinaryPrimitives.ReadUInt16LittleEndian(span[(position + 34)..]);
            uint externalAttributes = BinaryPrimitives.ReadUInt32LittleEndian(span[(position + 38)..]);
            uint localOffset = BinaryPrimitives.ReadUInt32LittleEndian(span[(position + 42)..]);

            int next = position + CentralFileHeaderLength + nameLength + extraLength + commentLength;
            if (next > end)
            {
                throw Malformed("ZIP central directory entry is out of range.");
            }

            if (startDisk != 0)
            {
                throw Malformed("ZIP entry starts on another disk.");
            }

            if (compressedSize == uint.MaxValue || uncompressedSize == uint.MaxValue || localOffset == uint.MaxValue)
            {
                throw Malformed("ZIP entry uses ZIP64 sizes, which are never written.");
            }

            byte[] name = span.Slice(position + CentralFileHeaderLength, nameLength).ToArray();
            entries.Add(new RawZipEntry(name, versionMadeBy, flags, method, crc, compressedSize,
                uncompressedSize, externalAttributes, localOffset));
            position = next;
        }

        return entries;
    }

    /// <summary>
    /// True when the entry's ZIP-level encryption flag is set. Payload packages never use ZIP
    /// encryption: the capsule already encrypts the whole package.
    /// </summary>
    public static bool IsEncrypted(RawZipEntry entry) => (entry.Flags & EncryptedFlag) != 0;

    /// <summary>Reads a <b>stored</b> entry's bytes and checks them against its CRC-32.</summary>
    public static byte[] ReadStored(byte[] package, RawZipEntry entry, string displayPath)
    {
        ReadOnlySpan<byte> span = package;
        long local = entry.LocalHeaderOffset;
        if (local + LocalFileHeaderLength > span.Length
            || BinaryPrimitives.ReadUInt32LittleEndian(span[(int)local..]) != LocalFileHeaderSignature)
        {
            throw Malformed($"Payload entry '{displayPath}' has no valid local file header.");
        }

        int at = (int)local;
        ushort localMethod = BinaryPrimitives.ReadUInt16LittleEndian(span[(at + 8)..]);
        ushort nameLength = BinaryPrimitives.ReadUInt16LittleEndian(span[(at + 26)..]);
        ushort extraLength = BinaryPrimitives.ReadUInt16LittleEndian(span[(at + 28)..]);
        long dataStart = local + LocalFileHeaderLength + nameLength + extraLength;

        if (dataStart > span.Length
            || !span.Slice(at + LocalFileHeaderLength, nameLength).SequenceEqual(entry.NameBytes))
        {
            throw Malformed($"Payload entry '{displayPath}' has a local header that disagrees with the central directory.");
        }

        if (localMethod != entry.Method)
        {
            throw Malformed($"Payload entry '{displayPath}' declares different compression methods in its two headers.");
        }

        if (entry.CompressedSize != entry.UncompressedSize)
        {
            throw Malformed($"Stored payload entry '{displayPath}' has different compressed and uncompressed sizes.");
        }

        if (dataStart + entry.CompressedSize > span.Length)
        {
            throw Malformed($"Payload entry '{displayPath}' runs past the end of the package.");
        }

        byte[] bytes = span.Slice((int)dataStart, (int)entry.CompressedSize).ToArray();
        if (Crc32(bytes) != entry.Crc32)
        {
            throw Malformed($"Payload entry '{displayPath}' fails its CRC-32 check.");
        }

        return bytes;
    }

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }

    /// <summary>The ZIP CRC-32 (ISO-HDLC). Not the CRC-32C that frames use.</summary>
    internal static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in data)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return crc ^ 0xFFFFFFFFu;
    }

    private static RecoveryException Malformed(string message) =>
        new(RecoveryErrorCategory.PackageMalformed, RecoveryStage.Package, message);
}
