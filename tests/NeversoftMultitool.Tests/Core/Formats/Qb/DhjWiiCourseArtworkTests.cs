// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Qb;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Qb;

public sealed class DhjWiiCourseArtworkTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData(0xE0A8CFC3u, 0x4A494AFFu)]
    [InlineData(0x46E96AC8u, 0x52384AFFu)]
    [InlineData(0x6FE0ED29u, 0x4A4563FFu)]
    public void OriginalCompactArtworkUsesItsPakIdentityAndDisplayCrop(uint imageChecksum, uint centerRgba)
    {
        var install = Path.Combine(paths.SampleBuildsDir ?? "",
            paths.ResolveBuildName("Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)"));
        Assert.SkipUnless(DhjWiiCourseArtwork.FindPackage(install) is not null, "The original Wii menu package is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var image = Assert.IsType<DecodedImage>(DhjWiiCourseArtwork.Read(install, imageChecksum, token));

        Assert.Equal(184, image.Width);
        Assert.Equal(129, image.Height);
        var center = (64 * image.Width + 92) * 4;
        Assert.Equal(centerRgba, BinaryPrimitives.ReadUInt32BigEndian(image.Pixels.Span[center..]));
        Assert.Null(DhjWiiCourseArtwork.Read(install, 0x12345678, token));
    }
}
