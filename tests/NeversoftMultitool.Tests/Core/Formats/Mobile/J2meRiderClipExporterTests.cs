// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Core.Formats.Texture;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class J2meRiderClipExporterTests(TestPaths paths)
{
    private const int FakeClip = 4;
    private const int FakeDuration = 300;

    [Theory]
    [InlineData(0, 256, "loop")]
    [InlineData(2, 257, "hold")]
    public void ExportsEachNativePhaseAtItsFirstMillisecond(int mode, int count, string playback)
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("nmt-rider-clip-");
        try
        {
            var source = new FakeRider(Path.Combine(root.FullName, "original.jar"), mode);
            var destination = Path.Combine(root.FullName, "clip.zip");
            Assert.True(J2meRiderClipExporter.CanExport(source, FakeClip));
            Assert.False(J2meRiderClipExporter.CanExport(source, FakeClip + 1));
            Assert.Equal(count, J2meRiderClipExporter.Export(destination, source, FakeClip, true, token));

            using var zip = ZipFile.OpenRead(destination);
            using var manifest = ReadManifest(zip);
            var clip = manifest.RootElement;
            Assert.Equal(FakeClip, clip.GetProperty("clipId").GetInt32());
            Assert.Equal(FakeDuration, clip.GetProperty("durationMilliseconds").GetInt32());
            Assert.True(clip.GetProperty("mirror").GetBoolean());
            Assert.Equal(playback, clip.GetProperty("playback").GetString());
            Assert.Equal(count + 1, zip.Entries.Count);

            var frames = clip.GetProperty("frames");
            Assert.Equal(count, frames.GetArrayLength());
            Assert.Equal(count, source.Rendered.Count);
            for (var index = 0; index < count; index++)
            {
                var terminal = index == 256;
                var phase = terminal ? 65535 : index * 256;
                var time = terminal ? FakeDuration : (index * FakeDuration + 255) / 256;
                Assert.Equal((phase, true), source.Rendered[index]);
                AssertFrame(frames[index], FormattableString.Invariant($"step_{index:D3}.png"), time, phase);
            }

            var pixels = ReadFrame(zip, "step_128.png");
            Assert.Equal((1, 1), (pixels.Width, pixels.Height));
            byte[] expected = [128, 0, 7, 255];
            Assert.Equal(expected, pixels.Pixels);
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public void UnsupportedTerminalAndOriginalSourceAliasLeaveDestinationsIntact()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("nmt-rider-clip-");
        try
        {
            var original = Path.Combine(root.FullName, "original.jar");
            var destination = Path.Combine(root.FullName, "clip.zip");
            File.WriteAllText(original, "original");
            File.WriteAllText(destination, "previous export");
            var hold = new FakeRider(original, 2, unsupportedPhase: 65535);
            var failure = Assert.Throws<InvalidDataException>(() =>
                J2meRiderClipExporter.Export(destination, hold, FakeClip, false, token));
            Assert.Contains("phase 65535 at 300 ms", failure.Message, StringComparison.Ordinal);
            Assert.Empty(hold.Rendered);
            Assert.Equal("previous export", File.ReadAllText(destination));

            var loop = new FakeRider(original, 0);
            Assert.Throws<InvalidDataException>(() =>
                J2meRiderClipExporter.Export(original, loop, FakeClip, false, token));
            Assert.Empty(loop.Rendered);
            Assert.Equal("original", File.ReadAllText(original));
            Assert.Equal(2, Directory.EnumerateFiles(root.FullName).Count());
        }
        finally
        {
            root.Delete(true);
        }
    }

    [CorpusFact]
    public void ProvingGroundClip24ExportsOneCompleteNativeLoop()
    {
        const string packageHash = "06fc12bbf51d9e2e53de2811ead2799ab3bfba98ca62d083dd725852fc50328e";
        const int clipId = 24;
        var token = TestContext.Current.CancellationToken;
        var input = MobileCorpus.Package(paths.SampleBuildsDir, packageHash);
        Assert.SkipWhen(!File.Exists(input), "Original Proving Ground J2ME package required.");
        var rider = PgRiderPoseSource.Open(new FileSystemAssetSource(input), packageHash, token);
        var root = Directory.CreateTempSubdirectory("nmt-rider-clip-");
        try
        {
            Assert.True(J2meRiderClipExporter.CanExport(rider, clipId));
            Assert.False(rider.SupportsPhase(clipId, 65535));
            var destination = Path.Combine(root.FullName, "clip.zip");
            Assert.Equal(256, J2meRiderClipExporter.Export(destination, rider, clipId, false, token));

            using var zip = ZipFile.OpenRead(destination);
            using var manifest = ReadManifest(zip);
            var clip = manifest.RootElement;
            Assert.Equal(clipId, clip.GetProperty("clipId").GetInt32());
            Assert.Equal(2050, clip.GetProperty("durationMilliseconds").GetInt32());
            Assert.Equal("loop", clip.GetProperty("playback").GetString());
            var frames = clip.GetProperty("frames");
            Assert.Equal(256, frames.GetArrayLength());
            AssertFrame(frames[0], "step_000.png", 0, 0);
            AssertFrame(frames[128], "step_128.png", 1025, 32768);
            AssertFrame(frames[255], "step_255.png", 2042, 65280);

            // Independent native viewport hashes in MobilePgPoseRender.json for the same source, phase and facing.
            AssertRetailPixels(zip, "step_000.png", "924c87fa85623caccbcf738bb20ad8c844f64316ba880781b0ee78ef0b78a48f");
            AssertRetailPixels(zip, "step_128.png", "d61f8d39c865cf33089fb54cf465c46812360254d08c188e40803859e4e1d332");
        }
        finally
        {
            root.Delete(true);
        }
    }

    private static JsonDocument ReadManifest(ZipArchive zip)
    {
        using var stream = zip.GetEntry("animation.json")!.Open();
        return JsonDocument.Parse(stream);
    }

    private static Ps2Texture ReadFrame(ZipArchive zip, string name)
    {
        using var stream = zip.GetEntry(name)!.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return Assert.Single(StandardImageFile.Parse(buffer.ToArray()).Textures);
    }

    private static void AssertFrame(JsonElement frame, string name, int time, int phase)
    {
        Assert.Equal(name, frame.GetProperty("file").GetString());
        Assert.Equal(time, frame.GetProperty("timeMilliseconds").GetInt32());
        Assert.Equal(phase, frame.GetProperty("phase").GetInt32());
    }

    private static void AssertRetailPixels(ZipArchive zip, string png, string sha256)
    {
        var pixels = ReadFrame(zip, png);
        Assert.Equal((128, 149), (pixels.Width, pixels.Height));
        Assert.Equal(sha256, Convert.ToHexStringLower(SHA256.HashData(pixels.Pixels!)));
    }

    private sealed class FakeRider(string sourcePath, int mode, int? unsupportedPhase = null) : IJ2meRiderPoseSource
    {
        public IReadOnlyList<int> ClipIds { get; } = [FakeClip];
        public int DefaultClipId => FakeClip;
        public int DefaultPhase => 0;
        public IReadOnlyList<string?> ClipExportSourcePaths { get; } = [sourcePath];
        internal List<(int Phase, bool Mirror)> Rendered { get; } = [];

        public J2meRiderClipTiming? GetClipTiming(int clipId) => clipId == FakeClip
            ? J2meRiderClipTiming.FromDurationUnits(FakeDuration / 50, mode)
            : null;

        public int? GetInitialPhase(int clipId) => throw new NotSupportedException();
        public IEnumerable<(int Index, int Phase)> GetKeys(int clipId) => throw new NotSupportedException();
        public bool SupportsPhase(int clipId, int phase) => clipId == FakeClip && phase != unsupportedPhase;
        public DecodedImage RenderDefault(CancellationToken token = default) => throw new NotSupportedException();
        public DecodedImage Render(int clipId, int phase, bool mirror, CancellationToken token = default) =>
            throw new NotSupportedException();

        public DecodedImage RenderPlaybackFrame(int clipId, int phase, bool mirror, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            Assert.Equal(FakeClip, clipId);
            Rendered.Add((phase, mirror));
            byte[] rgba = [(byte)(phase >> 8), (byte)(phase & 255), mirror ? (byte)7 : (byte)9, 255];
            return new DecodedImage(1, 1, rgba);
        }

        public void SavePng(string path, DecodedImage image, CancellationToken token = default) =>
            throw new NotSupportedException();
    }
}
