// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks one original Xbox input against the stored independent PCM oracle, explicitly and without writes.</summary>
public sealed class XboxPcmMediaDecoderCorpusTests(TestPaths paths)
{
    /// <summary>The real legacy header reaches Shared playback with exact samples, timestamps, EOF and replay.</summary>
    [CorpusFact]
    public async Task CarBrakeSquealMatchesIndependentPcmOracleThroughPlaybackProvider()
    {
        const string build = "Tony Hawk's Underground 2 (2004-8-25, Xbox - Final)";
        const string inputHash = "e8ef547ff099f9833e991f9a06e19a08877fee24cd1b00c3dc7306c2e0d9116d";
        const string pcmHash = "1dc19d8d2e330e4a26ab360fb58c3ace4df58d98145b978e93327d76b1206ef4";
        var token = TestContext.Current.CancellationToken;
        var builds = paths.SampleBuildsDir;
        Assert.SkipWhen(builds is null, "The original Xbox fixture is unavailable.");
        Assert.NotNull(builds);
        // This exact relative identity avoids a whole-build search or an ambiguous filename match.
        var path = Path.Combine(builds, build, "data", "pre", "TR_scripts", "sounds",
            "pcm", "Shared", "Auto", "CarBrakeSqueal.pcm");
        Assert.SkipWhen(!File.Exists(path), "The exact original Xbox fixture is unavailable.");
        Assert.Equal(inputHash, await HashFileAsync(path, token));

        var samples = new float[128];
        var bytes = new byte[256];
        byte[]? firstBlock = null;
        long frames = 0;
        var reachedEnd = false;
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var input = new MediaDecoderInput(path, "CarBrakeSqueal.pcm");
        await using (var decoder = Assert.IsType<PcmDecodedMediaDecoder>(
                         await new XboxPcmMediaDecoderProvider().TryOpenAsync(input, token)))
        {
            Assert.Equal(TimeSpan.FromTicks(30592L * TimeSpan.TicksPerSecond / 44100), decoder.Description.Duration);
            // The 30,592-frame file has 478 blocks. One further read must establish EOF.
            for (var block = 0; block < 479; block++)
            {
                var read = await decoder.ReadAudioAsync(samples, token);
                Assert.Equal(frames, read.StartFrame);
                Assert.Equal(TimeSpan.FromTicks(frames * TimeSpan.TicksPerSecond / 44100), read.Timestamp);
                if (read.FrameCount == 0)
                {
                    reachedEnd = true;
                    break;
                }
                Assert.Equal(64, read.FrameCount);
                for (var index = 0; index < read.FrameCount; index++)
                {
                    BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(index * 2),
                        checked((short)(samples[index] * 32768f)));
                }
                digest.AppendData(bytes, 0, read.FrameCount * 2);
                firstBlock ??= bytes.AsSpan(0, read.FrameCount * 2).ToArray();
                frames += read.FrameCount;
            }
            Assert.True(reachedEnd);
            Assert.Equal(30592L, frames);
            Assert.NotNull(firstBlock);
            // Oracle was produced independently by FFmpeg; it is not another invocation of Shared's kernel.
            Assert.Equal(pcmHash, Convert.ToHexStringLower(digest.GetHashAndReset()));
            await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.Zero, decoder.Selection), token);
            var replay = await decoder.ReadAudioAsync(samples, token);
            Assert.Equal(0L, replay.StartFrame);
            Assert.Equal(64, replay.FrameCount);
            for (var index = 0; index < replay.FrameCount; index++)
            {
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(index * 2),
                    checked((short)(samples[index] * 32768f)));
            }
            Assert.Equal(firstBlock, bytes.AsSpan(0, replay.FrameCount * 2).ToArray());
        }
        Assert.Equal(inputHash, await HashFileAsync(path, token));
    }

    /// <summary>Reads only the one named input through a read-only cursor; no corpus enumeration or output is created.</summary>
    private static async Task<string> HashFileAsync(string path, CancellationToken token)
    {
        await using var input = File.OpenRead(path);
        Assert.Equal(17256L, input.Length);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(input, token));
    }
}
