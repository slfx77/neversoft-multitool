using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Mobile;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ZodiacFontsCommandTests(TestPaths paths)
{
    [CorpusFact]
    public void FullExportPreservesMemberBytesDecodedStreamsAndAllAtlasMappings()
    {
        InTemporaryDirectory(root =>
        {
            var (input, archive, prc, carrier) = WriteSources(root);
            var output = Path.Combine(root, "export");
            Assert.Equal(0, ZodiacFontsCommand.Execute(input, archive, output, TestContext.Current.CancellationToken));
            using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "zodiac-fonts-manifest.json")));
            var manifest = json.RootElement;
            var assets = manifest.GetProperty("assets");
            Assert.Equal(ZodiacFontsCommand.AtlasPolicy, manifest.GetProperty("atlasPolicy").GetString());
            var members = manifest.GetProperty("members").EnumerateArray().ToArray();
            Assert.Equal(6, members.Length);
            foreach (var member in members)
            {
                var bytes = carrier.AsSpan(member.GetProperty("offset").GetInt32(),
                    member.GetProperty("storedBytes").GetInt32()).ToArray();
                Assert.Equal(Hash(bytes), member.GetProperty("sha256").GetString());
                Assert.Equal(bytes,
                    File.ReadAllBytes(Path.Combine(output, "source", member.GetProperty("name").GetString()!)));
            }

            var fonts = assets.GetProperty("fonts").EnumerateArray().ToArray();
            Assert.Equal(5, fonts.Length);
            Assert.Equal(357, fonts.Sum(font => font.GetProperty("glyphCount").GetInt32()));
            Assert.Equal(18, assets.GetProperty("icons").GetArrayLength());
            Assert.Equal(10, assets.GetProperty("fontSelectors").GetArrayLength());
            foreach (var font in fonts)
            {
                var directory = Path.Combine(output,
                    Path.GetFileNameWithoutExtension(font.GetProperty("name").GetString()!));
                Assert.Equal(256, font.GetProperty("codes").GetArrayLength());
                foreach (var (property, file) in new[]
                             { ("metadataStream", "metadata.bin"), ("pixelStream", "pixels.bin") })
                {
                    var decoded = font.GetProperty(property).GetProperty("decoded");
                    var bytes = File.ReadAllBytes(Path.Combine(directory, file));
                    Assert.Equal(decoded.GetProperty("data").GetBytesFromBase64(), bytes);
                    Assert.Equal(decoded.GetProperty("sha256").GetString(), Hash(bytes));
                }
            }

            var atlases = manifest.GetProperty("atlases").EnumerateArray().ToArray();
            Assert.Equal(26, atlases.Length);
            Assert.Equal(1803, atlases.Sum(atlas => atlas.GetProperty("rectangles").GetArrayLength()));
            foreach (var atlas in atlases)
            {
                var bytes = File.ReadAllBytes(Path.Combine(output, atlas.GetProperty("outputName").GetString()!));
                using var image = Image.Load<Rgba32>(bytes);
                var rgba = new byte[image.Width * image.Height * 4];
                image.CopyPixelDataTo(rgba);
                Assert.Equal(atlas.GetProperty("pngSha256").GetString(), Hash(bytes));
                Assert.Equal(atlas.GetProperty("rgbaSha256").GetString(), Hash(rgba));
                Assert.Equal(atlas.GetProperty("width").GetInt32(), image.Width);
                Assert.Equal(atlas.GetProperty("height").GetInt32(), image.Height);
                var cells = atlas.GetProperty("rectangles").EnumerateArray().ToArray();
                for (var index = 0; index < cells.Length; index++)
                {
                    Assert.Equal(index, cells[index].GetProperty("index").GetInt32());
                    Assert.Equal(16, cells[index].GetProperty("width").GetInt32());
                    Assert.Equal(16, cells[index].GetProperty("height").GetInt32());
                    Assert.InRange(cells[index].GetProperty("x").GetInt32(), 0, image.Width - 16);
                    Assert.InRange(cells[index].GetProperty("y").GetInt32(), 0, image.Height - 16);
                }
            }

            Assert.Equal(43, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
            Assert.Equal(prc, File.ReadAllBytes(input));
            Assert.Equal(carrier, File.ReadAllBytes(archive));
        });
    }

    [CorpusFact]
    public void ChangedIconMemberRejectsTheWholeExportBeforePublication()
    {
        InTemporaryDirectory(root =>
        {
            var (input, archive, prc, carrier) = WriteSources(root);
            var output = Path.Combine(root, "export");
            var icon = ZodiacArchive.GetFileList(carrier)
                .Single(entry => entry.Name.Equals("icons.fnt", StringComparison.OrdinalIgnoreCase));
            carrier[checked((int)(icon.Offset + icon.Size - 1))] ^= 1;
            File.WriteAllBytes(archive, carrier);
            Assert.Equal(1, ZodiacFontsCommand.Execute(input, archive, output));
            Assert.False(Directory.Exists(output));
            Assert.Equal(prc, File.ReadAllBytes(input));
            Assert.Equal(carrier, File.ReadAllBytes(archive));
        });
    }

    [CorpusFact]
    public void FinalManifestDestinationAliasProtectsAllEarlierAtlasAndSourceOutputs()
    {
        InTemporaryDirectory(root =>
        {
            var (input, archive, prc, carrier) = WriteSources(root);
            var adjacent = Path.Combine(root, "zodiac-fonts-manifest.json");
            byte[] original = [2, 4, 7, 16];
            File.WriteAllBytes(adjacent, original);
            Assert.Equal(1, ZodiacFontsCommand.Execute(input, archive, root));
            Assert.Equal(3, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length);
            Assert.Equal(original, File.ReadAllBytes(adjacent));
            Assert.Equal(prc, File.ReadAllBytes(input));
            Assert.Equal(carrier, File.ReadAllBytes(archive));
        });
    }

    [Fact]
    public void CancellationPrecedesInputAccess()
    {
        using var token = new CancellationTokenSource();
        token.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            ZodiacFontsCommand.Execute("absent", "absent", null, token.Token));
    }

    private (string Input, string Archive, byte[] Prc, byte[] Carrier) WriteSources(string root)
    {
        var prc = ZodiacCorpus.ReadPrc(paths);
        var carrier = ZodiacProjectionTests.ReadArchive(paths);
        var input = Path.Combine(root, "source.prc");
        var directory = Path.Combine(root, "carrier");
        Directory.CreateDirectory(directory);
        var archive = Path.Combine(directory, "THSL.dat");
        File.WriteAllBytes(input, prc);
        File.WriteAllBytes(archive, carrier);
        return (input, archive, prc, carrier);
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static void InTemporaryDirectory(Action<string> action)
    {
        var root = Path.Combine(Path.GetTempPath(), "zodiac-fonts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            action(root);
        }
        finally
        {
            var full = Path.GetFullPath(root);
            if (!string.Equals(Path.GetDirectoryName(full),
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())),
                    StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(full).StartsWith("zodiac-fonts-", StringComparison.Ordinal))
                throw new InvalidOperationException("Unexpected font test cleanup directory");
            Directory.Delete(full, true);
        }
    }
}