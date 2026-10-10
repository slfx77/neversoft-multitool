using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Tests.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.CLI;

public sealed class P8PoseRenderCommandTests(TestPaths paths)
{
    [Fact]
    public void OriginalJarRendersPngAndCompleteProvenanceAndSupportsRepeatOutput()
    {
        WithJar((input, output, _, _) =>
        {
            var original = File.ReadAllBytes(input);
            var request = new P8PoseRenderRequest(3);
            Assert.Equal(0, P8PoseRenderCommand.Execute(input, output, request));
            Assert.Equal(2, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
            using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "pose.json")));
            Assert.Equal(13, json.RootElement.GetProperty("resources").GetArrayLength());
            Assert.All(json.RootElement.GetProperty("resources").EnumerateArray(), resource =>
            {
                Assert.Equal("res.raw", resource.GetProperty("archive").GetString());
                Assert.True(resource.GetProperty("archiveOffset").GetInt32() > 0);
                Assert.Equal(64, resource.GetProperty("sha256").GetString()!.Length);
            });
            var profile = json.RootElement.GetProperty("assemblyProfile");
            Assert.Equal(64, profile.GetProperty("sinSha256").GetString()!.Length);
            Assert.Equal(64, profile.GetProperty("cacheDrawSha256").GetString()!.Length);
            Assert.Equal(25, json.RootElement.GetProperty("jointDefinitions").GetArrayLength());
            Assert.Equal(26, json.RootElement.GetProperty("render").GetProperty("components").GetArrayLength());
            var decoded = StandardImageFile.Parse(File.ReadAllBytes(Path.Combine(output, "pose.png")));
            Assert.True(decoded.Success, decoded.ErrorMessage);
            Assert.Equal(json.RootElement.GetProperty("rgbaSha256").GetString(),
                Hash(Assert.Single(decoded.Textures).Pixels));
            Assert.Equal(0, P8PoseRenderCommand.Execute(input, output, request));
            Assert.Equal(original, File.ReadAllBytes(input));
            var cropRequest = new P8PoseRenderRequest(3, 32767, true, true, -200, 300, 100, -100);
            Assert.Equal(0, P8PoseRenderCommand.Execute(input, output, cropRequest));
            using var crop = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "pose.json")));
            var state = crop.RootElement.GetProperty("render").GetProperty("request");
            Assert.Equal(-200, state.GetProperty("playerX").GetInt32());
            Assert.Equal(-100, state.GetProperty("cameraY").GetInt32());
            Assert.True(state.GetProperty("mirror").GetBoolean());
            var image = Assert.Single(StandardImageFile.Parse(File.ReadAllBytes(Path.Combine(output, "pose.png")))
                .Textures);
            Assert.Equal((96, 65), (image.Width, image.Height));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FinalManifestSourceOrAdjacentCopyCollisionPreservesEveryExistingFile(bool adjacent)
    {
        WithJar((input, output, _, _) =>
        {
            var neighbor = Path.Combine(Path.GetDirectoryName(input)!, "original-data.bin");
            File.WriteAllBytes(neighbor, [0x81, 0x12, 0, 0xff, 0x45]);
            Assert.Equal(0, P8PoseRenderCommand.Execute(input, output + "-control", new P8PoseRenderRequest(3)));
            Directory.CreateDirectory(output);
            var png = Path.Combine(output, "pose.png");
            var manifest = Path.Combine(output, "pose.json");
            byte[] previous = [0x62, 0x29, 0x01];
            File.WriteAllBytes(png, previous);
            File.Copy(adjacent ? neighbor : input, manifest);
            var original = File.ReadAllBytes(input);
            var neighboring = File.ReadAllBytes(neighbor);
            var copied = File.ReadAllBytes(manifest);
            Assert.Equal(1, P8PoseRenderCommand.Execute(input, output, new P8PoseRenderRequest(3)));
            Assert.Equal(previous, File.ReadAllBytes(png));
            Assert.Equal(copied, File.ReadAllBytes(manifest));
            Assert.Equal(original, File.ReadAllBytes(input));
            Assert.Equal(neighboring, File.ReadAllBytes(neighbor));
            Assert.Equal(2, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
        });
    }

    [Fact]
    public void MissingChangedCanvasAndUnverifiedModeRejectWithoutCreatingOutput()
    {
        WithJar((input, output, resources, canvas) =>
        {
            Assert.Equal(0, P8PoseRenderCommand.Execute(input, output + "-control", new P8PoseRenderRequest(3)));
            var directory = Path.GetDirectoryName(input)!;
            var missing = Path.Combine(directory, "missing.jar");
            P8SceneFileTests.WriteJar(missing, resources, canvasBytes: canvas);
            using (var archive = ZipFile.Open(missing, ZipArchiveMode.Update))
            {
                archive.GetEntry("a.class")!.Delete();
            }

            Assert.Throws<InvalidDataException>(() => P8PoseAssemblyFile.Read(missing, TestContext.Current.CancellationToken));
            Assert.Equal(1, P8PoseRenderCommand.Execute(missing, output, new P8PoseRenderRequest(3)));
            Assert.False(Directory.Exists(output));
            var changed = Path.Combine(directory, "changed.jar");
            var bytes = (byte[])canvas.Clone();
            bytes[^1] ^= 1;
            P8SceneFileTests.WriteJar(changed, resources, canvasBytes: bytes);
            Assert.Contains("source profile",
                Assert.Throws<InvalidDataException>(() => P8PoseAssemblyFile.Read(changed, TestContext.Current.CancellationToken)).Message);
            Assert.Equal(1, P8PoseRenderCommand.Execute(changed, output, new P8PoseRenderRequest(3)));
            Assert.False(Directory.Exists(output));
            var modeOne = Path.Combine(directory, "mode-one.jar");
            resources[55][0] = (byte)((resources[55][0] & 0xf0) | 1);
            P8SceneFileTests.WriteJar(modeOne, resources, canvasBytes: canvas);
            var parsed = P8PoseAssemblyFile.Read(modeOne);
            Assert.Equal(1, parsed.Poses.Clips[0].Mode);
            Assert.Contains("phase mode",
                Assert.Throws<InvalidDataException>(() =>
                    P8PoseAssemblyRenderer.Plan(parsed, new P8PoseRenderRequest(3), TestContext.Current.CancellationToken)).Message);
            Assert.Equal(1, P8PoseRenderCommand.Execute(modeOne, output, new P8PoseRenderRequest(3)));
            Assert.False(Directory.Exists(output));
        });
    }

    [Fact]
    public void UndefinedClip28OutOfRangeStateAndCancellationPreserveExistingOutput()
    {
        WithJar((input, output, _, _) =>
        {
            Assert.Equal(0, P8PoseRenderCommand.Execute(input, output, new P8PoseRenderRequest(3)));
            var before = Directory.GetFiles(output).ToDictionary(
                static path => Path.GetFileName(path),
                File.ReadAllBytes);
            var file = P8PoseAssemblyFile.Read(input);
            Assert.Contains("zero denominator",
                Assert.Throws<InvalidDataException>(() =>
                    P8PoseAssemblyRenderer.Plan(file, new P8PoseRenderRequest(28, 65535), TestContext.Current.CancellationToken)).Message);
            foreach (var request in new[]
                         { new P8PoseRenderRequest(28, 65535), new(3, CameraX: int.MinValue), new(255) })
            {
                Assert.Equal(1, P8PoseRenderCommand.Execute(input, output, request));
            }

            Assert.Equal(1,
                P8PoseRenderCommand.Execute(input, output, new P8PoseRenderRequest(3), new CancellationToken(true)));
            foreach (var pair in before)
            {
                Assert.Equal(pair.Value, File.ReadAllBytes(Path.Combine(output, pair.Key)));
            }

            Assert.Equal(before.Count, Directory.GetFiles(output).Length);
        });
    }

    private void WithJar(Action<string, string, Dictionary<int, byte[]>, byte[]> action)
    {
        var reference = MobileCorpus.Package(paths.SampleBuildsDir, "04668905f46a41212fba074ed081d9d1dd28cab71873ca7046ed155d13095e6a",
            Path.Combine("Tony Hawk's Project 8 (J2ME - Variants)", "Variants", "04668905f46a41212fba074ed081d9d1dd28cab71873ca7046ed155d13095e6a"));
        Assert.SkipWhen(!File.Exists(reference), "Mobile corpus unavailable.");
        using var archive = ZipFile.OpenRead(reference);
        using var stream = archive.GetEntry("a.class")!.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var canvas = buffer.ToArray();
        var directory = Path.Combine(Path.GetTempPath(), "p8-pose-render-command-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var resources = P8PoseFileTests.Fixture();
            // Retain both native clip records and expose the anomalous record
            // under ID 28 as well, without changing its original key bytes.
            var table = new byte[26 * 2];
            resources[54].CopyTo(table, 0);
            resources[54] = table;
            var (lookup, metrics, data) = P8BodyFileTests.Fixture();
            resources[51] = lookup;
            resources[52] = metrics;
            resources[56] = data;
            var input = Path.Combine(directory, "original.jar");
            P8SceneFileTests.WriteJar(input, resources, canvasBytes: canvas);
            Assert.Equal(13, P8PoseAssemblyFile.Read(input).Resources.Count);
            action(input, Path.Combine(directory, "output"), resources, canvas);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static string Hash(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}
