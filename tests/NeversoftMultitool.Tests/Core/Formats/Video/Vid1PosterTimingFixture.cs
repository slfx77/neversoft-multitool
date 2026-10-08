using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Vid1;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Builds small timing fixtures and compares their presentation with the retained complete decoder.</summary>
internal static class Vid1PosterTimingFixture
{
    /// <summary>Builds independent intra frames at the requested rational rate without real corpus dependencies.</summary>
    /// <param name="count">The positive frame count.</param><param name="numerator">The frame-rate numerator.</param>
    /// <param name="denominator">The frame-rate denominator.</param><returns>The complete synthetic container.</returns>
    internal static byte[] Create(int count, int numerator = 30, int denominator = 1) =>
        Vid1VideoTestBuilder.CreateVideoVid1(width: 32, height: 16,
            frameRateNumerator: numerator, frameRateDenominator: denominator,
            frames: Enumerable.Range(0, count).Select(index => new Vid1SyntheticVideoFrameSpec(
                0x2107, CurrentFrameStateWord: (uint)index)).ToArray());

    /// <summary>Returns the mathematically floored timestamp used by a rational frame schedule.</summary>
    /// <param name="ordinal">The presentation ordinal.</param><param name="numerator">The rate numerator.</param>
    /// <param name="denominator">The rate denominator.</param><returns>The boundary rounded down to one tick.</returns>
    internal static TimeSpan Time(int ordinal, int numerator = 30, int denominator = 1) =>
        TimeSpan.FromTicks((long)ordinal * denominator * TimeSpan.TicksPerSecond / numerator);

    /// <summary>Gets a presentation frame through the existing complete-file parser and provider.</summary>
    /// <param name="data">The complete synthetic container.</param><param name="ordinal">The desired presentation ordinal.</param>
    /// <returns>Owned BGRA pixels from the independent complete-file path.</returns>
    internal static Vid1DecodedBgraFrame LegacyFrame(byte[] data, int ordinal)
    {
        Assert.True(Vid1VideoFile.TryParse(data, "atvi.vid", out var file, out var error), error);
        var provider = new Vid1BgraPresentationFrameProvider(file!);
        Vid1DecodedBgraFrame? frame = null;
        for (var index = 0; index <= ordinal; index++) frame = provider.DecodeNextFrame();
        Assert.NotNull(frame);
        return frame;
    }

    /// <summary>Checks all output channels without assuming that two different synthetic frames have different pixels.</summary>
    /// <param name="expected">The complete-file BGRA result.</param><param name="actual">The adapter's RGBA result.</param>
    internal static void EqualPixels(Vid1DecodedBgraFrame expected, DecodedImage actual)
    {
        Assert.Equal(expected.Width, actual.Width);
        Assert.Equal(expected.Height, actual.Height);
        var rgba = actual.Pixels.ToArray();
        Assert.Equal(expected.Bgra8.Length, rgba.Length);
        for (var offset = 0; offset < rgba.Length; offset += 4)
        {
            Assert.Equal(expected.Bgra8[offset + 2], rgba[offset]);
            Assert.Equal(expected.Bgra8[offset + 1], rgba[offset + 1]);
            Assert.Equal(expected.Bgra8[offset], rgba[offset + 2]);
            Assert.Equal(expected.Bgra8[offset + 3], rgba[offset + 3]);
        }
    }

    /// <summary>Finds a fixture's frame envelope using its independently encoded root, head and frame extents.</summary>
    /// <param name="data">The bytes made by the synthetic builder.</param><param name="index">The decode index to locate.</param>
    /// <returns>The absolute FRAM offset; each fixture frame has one VIDD at offset plus 32.</returns>
    internal static int FrameOffset(byte[] data, int index)
    {
        var offset = checked((int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4, 4)));
        offset += checked((int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset + 4, 4)));
        for (var frame = 0; frame < index; frame++)
            offset += checked((int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset + 4, 4)));
        return offset;
    }
}
