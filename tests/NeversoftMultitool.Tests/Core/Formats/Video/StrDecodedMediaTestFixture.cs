using System.Buffers.Binary;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Adds independently encoded XA samples to the existing constant-color STR fixture.</summary>
internal static class StrDecodedMediaTestFixture
{
    internal const int AudioFramesPerSector = 2016;

    /// <summary>Keeps ten counted sectors per frame using padded video chunks and an optional valid XA sector.</summary>
    internal static byte[] Video(int frameCount = 4, bool audio = true, bool riff = false,
        int corruptOrdinal = -1)
    {
        var data = StrPosterFixture.Video(frameCount, brightOrdinal: 1, corruptOrdinal: corruptOrdinal);
        for (var frame = 0; frame < frameCount; frame++)
        {
            var first = data.AsSpan(frame * 10 * 2336, 2336);
            BinaryPrimitives.WriteUInt16LittleEndian(first[14..], audio ? (ushort)9 : (ushort)10);
            for (var sector = 1; sector < 10; sector++)
            {
                var offset = (frame * 10 + sector) * 2336;
                var target = data.AsSpan(offset, 2336);
                target.Clear();
                if (!audio || sector != 1)
                {
                    first[..40].CopyTo(target);
                    BinaryPrimitives.WriteUInt16LittleEndian(target[12..], checked((ushort)(sector - (audio ? 1 : 0))));
                    continue;
                }

                target[1] = target[5] = 3;
                target[2] = target[6] = 0x64;
                target[3] = target[7] = 0x01; // Stereo, 37800 Hz, four-bit ADPCM.
                // Filter zero/range zero: each nibble produces nibble * 4096 PCM16.
                // Even sound units are left; odd units are right.
                var packed = checked((byte)(((frame + 2) << 4) | (frame + 1)));
                for (var group = 0; group < 18; group++)
                {
                    target.Slice(8 + group * 128 + 16, 112).Fill(packed);
                }
            }
        }

        return riff ? StrStreamTestFixture.Riff(data) : data;
    }

    /// <summary>Verifies every channel, including opaque alpha, against an analytical fixture color.</summary>
    internal static void AssertColor(DecodedImage image, byte level)
    {
        Assert.Equal(16, image.Width);
        Assert.Equal(16, image.Height);
        var pixels = image.Pixels.Span;
        for (var offset = 0; offset < pixels.Length; offset += 4)
        {
            Assert.Equal(level, pixels[offset]);
            Assert.Equal(level, pixels[offset + 1]);
            Assert.Equal(level, pixels[offset + 2]);
            Assert.Equal((byte)255, pixels[offset + 3]);
        }
    }

    /// <summary>Verifies complete interleaved stereo frames, without using the production XA decoder as an oracle.</summary>
    internal static void AssertStereo(ReadOnlySpan<float> samples, float left, float right)
    {
        Assert.Equal(0, samples.Length % 2);
        for (var offset = 0; offset < samples.Length; offset += 2)
        {
            Assert.Equal(left, samples[offset]);
            Assert.Equal(right, samples[offset + 1]);
        }
    }
}
