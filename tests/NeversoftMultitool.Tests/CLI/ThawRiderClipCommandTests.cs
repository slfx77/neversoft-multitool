// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Tests.Helpers;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ThawRiderClipCommandTests(TestPaths paths)
{
    private const string Prefix = "nmt-thaw-rider-clip-";

    [CorpusTheory]
    [InlineData("Tony Hawk's American Wasteland (2005-10-28, J2ME - Final; 1.2.67)")]
    [InlineData("Tony Hawk's American Wasteland (2005-11-9, J2ME - Final; 1.0.83-1330e9a8)")]
    public async Task ActorThumbnailIsIdenticalFromPackageInstallAndChunk(string build)
    {
        var install = Path.Combine(paths.SampleBuildsDir ?? "", build);
        var package = MobileCorpus.PackageIn(install);
        var primary = Path.Combine(install, "Contents", "game.0");
        Assert.SkipUnless(File.Exists(package) && File.Exists(primary), "Original handset package or loose chunks unavailable.");
        var token = TestContext.Current.CancellationToken;
        var scratch = Directory.CreateTempSubdirectory(Prefix);
        try
        {
            var packed = Path.Combine(scratch.FullName, "package");
            var loose = Path.Combine(scratch.FullName, "install");
            var unpacked = Path.Combine(scratch.FullName, "chunk");
            await ExportThumbnail(package, packed);
            await ExportThumbnail(install, loose);
            await ExportThumbnail(primary, unpacked);

            var portrait = await File.ReadAllBytesAsync(Path.Combine(packed, "rider.png"), token);
            Assert.Equal(portrait, await File.ReadAllBytesAsync(Path.Combine(loose, "rider.png"), token));
            Assert.Equal(portrait, await File.ReadAllBytesAsync(Path.Combine(unpacked, "rider.png"), token));
            using var thumbnail = new MemoryStream(portrait);
            var decoded = StandardImageFile.ParseInput(thumbnail, token);
            Assert.True(decoded.Success, decoded.ErrorMessage);
            var texture = Assert.Single(decoded.Textures);
            Assert.Equal((96, 75), (texture.Width, texture.Height));
            Assert.Contains(Enumerable.Range(0, texture.Width * texture.Height), index => texture.Pixels![4 * index + 3] != 0);

            async Task ExportThumbnail(string source, string target)
            {
                var parsed = ActorThumbnailsCommand.Create().Parse([source, "-o", target]);
                Assert.Empty(parsed.Errors);
                Assert.Equal(0, await parsed.InvokeAsync(
                    new InvocationConfiguration { EnableDefaultExceptionHandler = false }, token));
                Assert.Single(Directory.EnumerateFiles(target));
            }
        }
        finally
        {
            TestDirectoryCleanup.Delete(scratch.FullName, Path.GetTempPath(), Prefix);
        }
    }

    [CorpusTheory]
    [InlineData("Tony Hawk's American Wasteland (2005-10-28, J2ME - Final; 1.2.67)", "1.2.67", 2, false)]
    [InlineData("Tony Hawk's American Wasteland (2005-11-9, J2ME - Final; 1.0.83-1330e9a8)", "1.0.83", 2, true)]
    [InlineData("Tony Hawk's American Wasteland (2005-10-28, J2ME - Final; 1.2.67)", "1.2.67", 0, false)]
    public async Task OriginalRiderClipExportsAuthoredStepTimes(string build, string profile, int clipId, bool mirror)
    {
        var package = MobileCorpus.PackageIn(Path.Combine(paths.SampleBuildsDir ?? "", build));
        Assert.SkipUnless(File.Exists(package), "Original American Wasteland handset package unavailable.");
        var token = TestContext.Current.CancellationToken;
        var scratch = Directory.CreateTempSubdirectory(Prefix);
        try
        {
            var output = Path.Combine(scratch.FullName, "rider.zip");
            List<string> arguments = [package, "--clip", clipId.ToString(CultureInfo.InvariantCulture), "-o", output];
            if (mirror)
            {
                arguments.Add("--mirror");
            }

            var parsed = J2meRiderClipCommand.Create().Parse(arguments.ToArray());
            Assert.Empty(parsed.Errors);
            Assert.Equal(0, await parsed.InvokeAsync(
                new InvocationConfiguration { EnableDefaultExceptionHandler = false }, token));

            await using var zip = await ZipFile.OpenReadAsync(output, token);
            await using var manifestStream = await zip.GetEntry("animation.json")!.OpenAsync(token);
            using var manifest = await JsonDocument.ParseAsync(manifestStream, cancellationToken: token);
            var clip = manifest.RootElement;
            var loop = clipId == 2;
            Assert.Equal(clipId, clip.GetProperty("clipId").GetInt32());
            Assert.Equal(loop ? 700 : 650, clip.GetProperty("durationMilliseconds").GetInt32());
            Assert.Equal(mirror, clip.GetProperty("mirror").GetBoolean());
            Assert.Equal(loop ? "loop" : "hold", clip.GetProperty("playback").GetString());

            int[] times = loop ? [0, 140, 280, 420, 560] : [0, 17, 33, 50, 150, 250, 350, 450, 550, 650];
            var names = Enumerable.Range(0, times.Length)
                .Select(index => FormattableString.Invariant($"step_{index:D3}.png")).ToArray();
            Assert.Equal([.. names, "animation.json"], zip.Entries.Select(entry => entry.FullName));
            var frames = clip.GetProperty("frames");
            Assert.Equal(times.Length, frames.GetArrayLength());
            for (var index = 0; index < times.Length; index++)
            {
                var frame = frames[index];
                Assert.Equal(names[index], frame.GetProperty("file").GetString());
                Assert.Equal(times[index], frame.GetProperty("timeMilliseconds").GetInt32());
                Assert.Equal(times[index], frame.GetProperty("phase").GetInt32());
            }

            var referenceFrame = loop ? 1 : times.Length - 1;
            await using var png = await zip.GetEntry(names[referenceFrame])!.OpenAsync(token);
            using var pngBytes = new MemoryStream();
            await png.CopyToAsync(pngBytes, token);
            pngBytes.Position = 0;
            var decoded = StandardImageFile.ParseInput(pngBytes, token);
            Assert.True(decoded.Success, decoded.ErrorMessage);
            var texture = Assert.Single(decoded.Textures);
            Assert.Equal((140, 110), (texture.Width, texture.Height));

            await using var goldensFile = File.OpenRead(Path.Combine(paths.GoldenFilesDir!, "ThawAnimation.json"));
            using var goldens = await JsonDocument.ParseAsync(goldensFile, cancellationToken: token);
            var revision = Assert.Single(goldens.RootElement.EnumerateArray(),
                row => row.GetProperty("profile").GetString() == profile);
            var pose = Assert.Single(revision.GetProperty("poses").EnumerateArray(), row =>
                row.GetProperty("sequenceIndex").GetInt32() == clipId &&
                row.GetProperty("milliseconds").GetInt32() == times[referenceFrame] &&
                row.GetProperty("positiveDirection").GetBoolean() == mirror);
            Assert.Equal(pose.GetProperty("rgbaSha256").GetString(),
                Convert.ToHexStringLower(SHA256.HashData(texture.Pixels!)));
        }
        finally
        {
            TestDirectoryCleanup.Delete(scratch.FullName, Path.GetTempPath(), Prefix);
        }
    }
}
