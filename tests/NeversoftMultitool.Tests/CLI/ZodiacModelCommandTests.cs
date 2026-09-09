using System.Buffers.Binary;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ZodiacModelCommandTests(TestPaths paths)
{
    [Fact]
    public void Execute_RawBankWritesBothGlbsExactPayloadsAndManifest()
    {
        InTemporaryDirectory(root =>
        {
            var payload = ZodiacCorpus.MinimalModel();
            var bank = ZodiacCorpus.Bank(payload, ZodiacCorpus.LiteralLz77(payload));
            var input = Path.Combine(root, "modldata.bin");
            var output = Path.Combine(root, "models");
            File.WriteAllBytes(input, bank);
            Assert.Equal(0, ZodiacModelCommand.Execute(input, output, token: TestContext.Current.CancellationToken));
            Assert.Equal(bank, File.ReadAllBytes(input));
            Assert.Equal(payload, File.ReadAllBytes(Path.Combine(output, "model_00.s3d")));
            Assert.Equal(payload, File.ReadAllBytes(Path.Combine(output, "model_01.s3d")));
            foreach (var path in Directory.GetFiles(output, "*.glb"))
            {
                using var glb = ReadGlbJson(path);
                Assert.Single(glb.RootElement.GetProperty("meshes").EnumerateArray());
                Assert.False(glb.RootElement.TryGetProperty("animations", out _));
            }

            Assert.Equal(2, Directory.GetFiles(output, "*.glb").Length);
            using var manifest =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "zodiac-model-manifest.json")));
            Assert.Equal(2, manifest.RootElement.GetProperty("models").GetArrayLength());
            Assert.Contains("Rigid rotations", manifest.RootElement.GetProperty("limitations").GetString());
        });
    }

    [Fact]
    public void Execute_SelectedClipProducesActualMorphAnimationWithExplicitTickRate()
    {
        InTemporaryDirectory(root =>
        {
            var payload = ZodiacCorpus.MinimalModel();
            var input = Path.Combine(root, "modldata.bin");
            File.WriteAllBytes(input, ZodiacCorpus.Bank(payload, payload));
            var output = Path.Combine(root, "models");
            Assert.Equal(0, ZodiacModelCommand.Execute(input, output, clipIndex: 0, ticksPerSecond: 30,
                token: TestContext.Current.CancellationToken));
            Assert.Single(Directory.GetFiles(output, "*.glb"));
            using var glb = ReadGlbJson(Path.Combine(output, "model_00_anim_000.glb"));
            var animation = Assert.Single(glb.RootElement.GetProperty("animations").EnumerateArray());
            Assert.Equal("weights",
                animation.GetProperty("channels")[0].GetProperty("target").GetProperty("path").GetString());
            var model = GbaThps4RiderModel.TryParsePayload(payload)!;
            var document = ZodiacModelCommand.BuildDocument(model, 0, 30);
            var channel = Assert.Single(document.Animations).MorphChannel;
            Assert.NotNull(channel);
            Assert.Equal(new[] { 0, 1f / 30 }, channel.Times);
            Assert.Equal(new float[] { 0, 1 }, channel.Weights);
        });
    }

    [Fact]
    public void Execute_InvalidSelectionAndAliasDoNotWriteOrReplaceSource()
    {
        InTemporaryDirectory(root =>
        {
            var payload = ZodiacCorpus.MinimalModel();
            var bank = ZodiacCorpus.Bank(payload, payload);
            var input = Path.Combine(root, "model_00.s3d");
            File.WriteAllBytes(input, bank);
            var output = Path.Combine(root, "models");
            Assert.Equal(1, ZodiacModelCommand.Execute(input, output, 2));
            Assert.Equal(1, ZodiacModelCommand.Execute(input, output, clipIndex: 1));
            Assert.Equal(1, ZodiacModelCommand.Execute(input, output, ticksPerSecond: float.NaN));
            Assert.Equal(1, ZodiacModelCommand.Execute(input, output, exportTexturePages: true));
            Assert.False(Directory.Exists(output));
            Assert.Equal(1, ZodiacModelCommand.Execute(input, root));
            Assert.Equal(bank, File.ReadAllBytes(input));
            Assert.False(File.Exists(Path.Combine(root, "model_00.glb")));
            Assert.False(File.Exists(Path.Combine(root, "zodiac-model-manifest.json")));
        });
    }

    [Fact]
    public void Execute_PreCancelledStopsBeforeReadingOrWriting()
    {
        Assert.Throws<OperationCanceledException>(() =>
            ZodiacModelCommand.Execute("missing", null, token: new CancellationToken(true)));
    }

    [Fact]
    public void Corpus_SharedStandaloneNullPoseRetainsOrdinaryGbaWriterBytes()
    {
        var models = ZodiacModelBank.Parse(ZodiacCorpus.ReadMember(paths, "modldata.lvc"), TestContext.Current.CancellationToken);
        var textureBank = ZodiacTextureBank.Parse(ZodiacCorpus.ReadMember(paths, "textures.lvc"));
        var page = ZodiacTextureBank.BuildPage(textureBank, ZodiacModelCommand.HawkParts);
        var rom = ZodiacCorpus.ReadGbaRom(paths);
        var complex = GbaThps4RiderModel.TryLocate(rom)!;
        foreach (var entry in models)
        {
            var record = rom.AsSpan(complex.DirectoryOffset + entry.Index * 8, 8).ToArray();
            var native = new GbaThps4RiderNativeSource(record, rom);
            var expected = new ModelDocument { Name = $"zodiac_model_{entry.Index:D2}" };
            GbaThps4RiderGeometryWriter.Populate(expected, native);
            var actual = new ModelDocument { Name = $"zodiac_model_{entry.Index:D2}" };
            GbaThps4RiderGeometryWriter.Populate(actual, entry.Model, entry.Index == 0 ? page : null, poseReader: null);
            Assert.Equal(expected.TriangleCount, actual.TriangleCount);
            Assert.Equal(ModelExportService.BuildGlbBytes(expected).GlbBytes,
                ModelExportService.BuildGlbBytes(actual).GlbBytes);
            if (entry.Index != 0)
            {
                continue;
            }

            var clip = GbaThps4RiderModel.ReadClips(entry.Model).First(clip => clip.TickCount > 1);
            var expectedAnimation = new ModelDocument { Name = "zodiac_model_00" };
            Assert.True(GbaThps4RiderAnimatedWriter.TryPopulate(expectedAnimation, native, clip.Index));
            var actualAnimation = new ModelDocument { Name = "zodiac_model_00" };
            Assert.True(GbaThps4RiderAnimatedWriter.TryPopulate(actualAnimation, entry.Model, clip.Index, page,
                poseReader: null));
            Assert.NotEmpty(actualAnimation.Animations);
            Assert.Equal(ModelExportService.BuildGlbBytes(expectedAnimation).GlbBytes,
                ModelExportService.BuildGlbBytes(actualAnimation).GlbBytes);
        }
    }

    private static JsonDocument ReadGlbJson(string path)
    {
        var bytes = File.ReadAllBytes(path);
        Assert.Equal(0x46546C67u, BinaryPrimitives.ReadUInt32LittleEndian(bytes));
        var length = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(12, 4));
        return JsonDocument.Parse(bytes.AsMemory(20, length));
    }

    private static void InTemporaryDirectory([JetBrains.Annotations.InstantHandle] Action<string> action)
    {
        var root = Path.Combine(Path.GetTempPath(), "nmt-zodiac-model-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            action(root);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}