using System.Globalization;
using NeversoftMultitool.Core.Formats.Vid1;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Supplies an uncoded intra macroblock with observable reconstruction options and no corpus dependency.</summary>
internal static class Vid1PosterOptionsFixture
{
    /// <summary>Creates fixed settings without reading or changing process environment variables.</summary>
    /// <param name="offset">The constant intra reconstruction value.</param><param name="lowPeek">The explicit low-peek choice.</param>
    /// <param name="bundleB">Whether residual coefficients use bundle B.</param><param name="rounding">The optional explicit rounding bit.</param>
    /// <returns>Options whose unspecified pixel settings use their ordinary defaults.</returns>
    internal static Vid1DecoderOptions Options(int offset = 128, bool lowPeek = false, bool bundleB = false, int? rounding = null) =>
        Vid1DecoderOptions.FromEnvironment(name => name switch
        {
            "VID1_A878_PREDICT" => "none",
            "VID1_A878_WRITE_OFFSET" => offset.ToString(CultureInfo.InvariantCulture),
            "VID1_INTER_RESIDUAL_BUNDLE" => bundleB ? "B" : "A",
            "VID1_ROUNDING_BIAS" => rounding?.ToString(CultureInfo.InvariantCulture),
            _ => null
        }, lowPeek);

    /// <summary>Encodes three complete one-macroblock intra frames whose planes equal the selected write offset.</summary>
    /// <returns>A 16-by-16 VID1 container at 30 fps.</returns>
    /// <remarks>Tag 20FF selects threshold index seven and quantizer 31, so uncoded blocks have no DC predecode.
    /// The payload's 1|0|0011 bits select raw code three, feature zero and selector zero: six uncoded intra blocks.</remarks>
    internal static byte[] CreateVideo() => Vid1VideoTestBuilder.CreateVideoVid1(width: 16, height: 16,
        frameRateNumerator: 30, frameRateDenominator: 1, frames:
        [new(0x20FF, IntraDcThresholdIndex: 7, Quantizer: 31, CodedPayload: [0x8C, 0, 0, 0]),
         new(0x20FF, IntraDcThresholdIndex: 7, Quantizer: 31, CodedPayload: [0x8C, 0, 0, 0]),
         new(0x20FF, IntraDcThresholdIndex: 7, Quantizer: 31, CodedPayload: [0x8C, 0, 0, 0])]);

    /// <summary>Checks every pixel against an explicit color instead of comparing two possibly neutral fallback decodes.</summary>
    /// <param name="image">The poster or source image.</param><param name="red">The expected red channel.</param>
    /// <param name="green">The expected green channel.</param><param name="blue">The expected blue channel.</param>
    internal static void AssertColor(DecodedImage image, byte red, byte green, byte blue)
    {
        var pixels = image.Pixels.ToArray();
        Assert.Equal(image.Width * image.Height * 4, pixels.Length);
        for (var offset = 0; offset < pixels.Length; offset += 4)
        {
            Assert.Equal(red, pixels[offset]);
            Assert.Equal(green, pixels[offset + 1]);
            Assert.Equal(blue, pixels[offset + 2]);
            Assert.Equal((byte)255, pixels[offset + 3]);
        }
    }
}
