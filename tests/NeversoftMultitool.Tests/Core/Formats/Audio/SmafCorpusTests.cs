using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class SmafCorpusTests(TestPaths paths)
{
    internal const string PackageHash = "7a90c4a5d373366ef7cf6d2f503d70e26cb4593bb4fe10babd3c2ffec761b8e1";

    [CorpusFact]
    public void AllFiveScoresMatchIndependentCompletePcmIncludingEveryRelease()
    {
        using var golden =
            JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "MobileSmafAudio.json")));
        Assert.Equal(golden.RootElement.GetProperty("tableSha256").GetString(), SmafPortableFmRenderer.SynthesisTableSha256);
        long frames = 0;
        var directCommands = 0;
        for (var id = 70; id <= 74; id++)
        {
            var expected = golden.RootElement.GetProperty("renders").EnumerateArray()
                .Single(row => row.GetProperty("name").GetString() == $"resource-{id}");
            var file = SmafFile.Parse(ReadOriginal(paths, id), TestContext.Current.CancellationToken);
            using var pcm = new MemoryStream();
            var actual = SmafPortableFmRenderer.Render(file, pcm, token: TestContext.Current.CancellationToken);
            Assert.Equal(expected.GetProperty("frames").GetInt64(), actual.Frames);
            Assert.Equal(expected.GetProperty("sourceFrames").GetInt64(), file.DurationMilliseconds * 48L);
            Assert.Equal(expected.GetProperty("releaseFrames").GetInt64(), actual.ReleaseFrames);
            Assert.Equal(expected.GetProperty("operatorSteps").GetInt64(), actual.OperatorSteps);
            Assert.Equal(expected.GetProperty("pcmSha256").GetString(), actual.PcmSha256);
            Assert.Equal(actual.Frames * 4, pcm.Length);
            Assert.Equal(actual.PcmSha256,
                Convert.ToHexStringLower(SHA256.HashData(pcm.GetBuffer().AsSpan(0, checked((int)pcm.Length)))));
            Assert.Equal(48000, actual.Rate);
            Assert.Equal(2, actual.Channels);
            Assert.True(actual.Timeline.FinalNativeNoteCounters.All(counter => counter == 0));
            directCommands += actual.ExtendedPitches.Count;
            frames += actual.Frames;
        }

        Assert.Equal(5_063_058, frames);
        Assert.Equal(295, directCommands);
    }

    [CorpusFact]
    public void OperatorOutputAndReleaseBudgetsFailRatherThanSilentlyShortenAudio()
    {
        var file = SmafFile.Parse(ReadOriginal(paths, 70));
        using var output = new MemoryStream();
        Assert.Throws<InvalidDataException>(() => SmafPortableFmRenderer.Render(file, output,
            new SmafPortableFmRenderer.Limits(1)));
        Assert.Throws<InvalidDataException>(() => SmafPortableFmRenderer.Render(file, output,
            new SmafPortableFmRenderer.Limits(MaximumOutputFrames: 1)));
        Assert.Throws<InvalidDataException>(() => SmafPortableFmRenderer.Render(file, Stream.Null,
            new SmafPortableFmRenderer.Limits(MaximumReleaseFrames: 0), TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => SmafPortableFmRenderer.Render(file, output,
            new SmafPortableFmRenderer.Limits(256000001)));
    }

    [CorpusFact]
    public void CancellationDuringOutputStopsFurtherSynthesis()
    {
        var file = SmafFile.Parse(ReadOriginal(paths, 71));
        using var cancel = new CancellationTokenSource();
        using var output = new CancellingStream(cancel);
        Assert.Throws<OperationCanceledException>(() =>
            SmafPortableFmRenderer.Render(file, output, token: cancel.Token));
        Assert.Equal(16384, output.Length);
    }

    internal static byte[] ReadOriginal(TestPaths paths, int id)
    {
        Assert.SkipUnless(paths.HasSampleBuilds, "Mobile corpus required.");
        var path = MobileCorpus.Package(paths.SampleBuildsDir, PackageHash,
            Path.Combine("Tony Hawk's Proving Ground (J2ME - Variants)", "Variants", PackageHash));
        using var source = File.OpenRead(path);
        Assert.Equal(PackageHash, Convert.ToHexStringLower(SHA256.HashData(source)));
        source.Position = 0;
        using var jar = new ZipArchive(source, ZipArchiveMode.Read);
        using var entry = jar.GetEntry("res5.raw")!.Open();
        using var bytes = new MemoryStream();
        entry.CopyTo(bytes);
        var raw = bytes.ToArray();
        var body = 5 + raw[4] * 10;
        for (var index = 0; index < raw[4]; index++)
        {
            var at = 5 + index * 10;
            if (raw[at] != id)
            {
                continue;
            }

            var offset = checked(body + (int)BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(at + 2)));
            var length = checked((int)BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(at + 6)));
            return raw.AsSpan(offset, length).ToArray();
        }

        throw new InvalidDataException($"Original SMAF resource {id} missing.");
    }

    private sealed class CancellingStream(CancellationTokenSource cancel) : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count)
        {
            base.Write(buffer, offset, count);
            cancel.Cancel();
        }
    }
}
