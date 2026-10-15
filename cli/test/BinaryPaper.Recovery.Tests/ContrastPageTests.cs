// Copyright 2026 BinaryPaper
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using BinaryPaper.Recovery.ImageVectors;
using BinaryPaper.Recovery.Images;
using Xunit;

namespace BinaryPaper.Recovery.Tests;

public sealed class ContrastPageTests
{
    [Theory]
    [InlineData(false, false, 0)]
    [InlineData(false, true, 0)]
    [InlineData(true, false, 0)]
    [InlineData(true, true, 1)]
    public void LocalContrastRecoversSoftModulesDuringTheCloserLook(bool closerLook, bool contrast, int expected)
    {
        (byte[] payload, byte[] image) = SoftSymbol();
        var policy = new ImagePolicy
        {
            RectifySymbols = closerLook,
            EnhanceContrast = contrast,
            PredictNeighbours = false,
        };

        PageImageResult result = new PageImageReader(policy).Read("soft-symbol.png", image);

        Assert.False(result.Truncated);
        Assert.Equal(expected, result.Symbols.Count);
        foreach (DecodedSymbol symbol in result.Symbols) Assert.Equal(payload, symbol.Payload);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(1.0)]
    [InlineData(3.0)]
    public void ContrastProcessingPreservesTheOriginalPixelBuffer(double sigma)
    {
        byte[] pixels = [20, 210, 40, 240, 80, 140, 10, 200, 30];
        byte[] original = (byte[])pixels.Clone();

        _ = PageFilter.ContrastBinary(pixels, 3, 3, sigma, 2, 128);

        Assert.Equal(original, pixels);
    }

    private static (byte[] Payload, byte[] Png) SoftSymbol()
    {
        byte[] payload = new byte[2810];
        new Random(119).NextBytes(payload);
        var hints = new Dictionary<ZXing.EncodeHintType, object>
        {
            [ZXing.EncodeHintType.CHARACTER_SET] = "ISO-8859-1",
            [ZXing.EncodeHintType.ERROR_CORRECTION] = ZXing.QrCode.Internal.ErrorCorrectionLevel.L,
            [ZXing.EncodeHintType.QR_VERSION] = 40,
            [ZXing.EncodeHintType.MARGIN] = 4,
        };
        var matrix = new ZXing.QrCode.QRCodeWriter().encode(
            Encoding.Latin1.GetString(payload), ZXing.BarcodeFormat.QR_CODE, 0, 0, hints);
        const int pitch = 3;
        int side = matrix.Width * pitch;
        var pixels = new byte[side * side];
        for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
                pixels[y * side + x] = matrix[x / pitch, y / pitch] ? (byte)0 : (byte)255;

        // Deterministic optical softness, with no private image or payload in the fixture.
        return (payload, PngWriter.WriteGrey(PageFilter.Blur(pixels, side, side, 1.6), side, side));
    }
}
