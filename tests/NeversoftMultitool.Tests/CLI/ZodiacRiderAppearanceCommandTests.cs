using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ZodiacRiderAppearanceCommandTests(TestPaths paths)
{
    [CorpusFact]
    public void DefaultHawkAndAlternateOutfitExportTheirExactFaceSelections()
    {
        var model = ZodiacModelBank.Parse(ZodiacCorpus.ReadMember(paths, "modldata.lvc"))[0].Model;
        foreach (var outfit in new[] { 0, 8, 24, 28, 29 })
        {
            var appearance = ZodiacRiderAppearance.TryCreate(model.Data, outfit)!;
            var pose = ZodiacModelPose.TryCreate(model.Data)!.WithAlternatePart(appearance.SelectedOutfit
                .AlternatePart);
            var positions = pose.ReadGlbFrame(0).ToHashSet();
            var document = ZodiacModelCommand.BuildDocument(model, null, outfitIndex: outfit);
            Assert.Equal(appearance.ReadSelectedFaces(model).Length, document.TriangleCount);
            foreach (var primitive in Assert.Single(document.Meshes).Primitives)
            {
                foreach (var vertex in primitive.Vertices)
                {
                    Assert.Contains(vertex.Position, positions);
                }
            }

            if (outfit is not (28 or 29))
            {
                continue;
            }

            var animated = ZodiacModelCommand.BuildDocument(model, 101, outfitIndex: outfit);
            Assert.NotEmpty(animated.Animations);
            foreach (var primitive in Assert.Single(animated.Meshes).Primitives)
            {
                foreach (var target in primitive.MorphTargets ?? [])
                {
                    var frame = int.Parse(target.Name[(target.Name.LastIndexOf("_f", StringComparison.Ordinal) + 2)..]);
                    var points = pose.ReadGlbFrame(frame);
                    for (var i = 0; i < primitive.Vertices.Length; i++)
                    {
                        Assert.Contains(points, point =>
                        Vector3.Distance(point, primitive.Vertices[i].Position + target.PositionDeltas[i]) < 0.00002f);
                    }
                }
            }
        }
    }

    [CorpusFact]
    public void ExplicitAppearanceManifestPreservesNativeRecordsAndOriginals()
    {
        var root = Path.Combine(Path.GetTempPath(), "zodiac-outfit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var bank = ZodiacCorpus.ReadMember(paths, "modldata.lvc");
            var texture = ZodiacCorpus.ReadMember(paths, "textures.lvc");
            var input = Path.Combine(root, "modldata.bin");
            var textures = Path.Combine(root, "textures.bin");
            File.WriteAllBytes(input, bank);
            File.WriteAllBytes(textures, texture);
            var output = Path.Combine(root, "export");
            Assert.Equal(0, ZodiacModelCommand.Execute(input, output, 0, textureInput: textures,
                token: TestContext.Current.CancellationToken, outfitIndex: 29, boardIndex: 189));
            Assert.Equal(bank, File.ReadAllBytes(input));
            Assert.Equal(texture, File.ReadAllBytes(textures));
            using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "zodiac-model-manifest.json")));
            var appearance = json.RootElement.GetProperty("nativeAppearance");
            Assert.Equal(29, appearance.GetProperty("outfitIndex").GetInt32());
            Assert.Equal(0xA23A0 + 29 * 36, appearance.GetProperty("outfitRecordOffset").GetInt32());
            Assert.Equal(189, appearance.GetProperty("boardIndex").GetInt32());
            Assert.Equal(0xD5, appearance.GetProperty("faceMask").GetInt32());
            Assert.Equal(2, appearance.GetProperty("alternatePart").GetInt32());
            Assert.Equal(217, appearance.GetProperty("selectedFaces").GetArrayLength());
            Assert.Equal(28,
                appearance.GetProperty("selectedFaces").EnumerateArray()
                    .Count(row => row.GetProperty("alternate").GetBoolean()));
            Assert.Equal(6, appearance.GetProperty("parts").GetArrayLength());
            Assert.Contains("mindy_body",
                appearance.GetProperty("parts").EnumerateArray().Select(row => row.GetProperty("name").GetString()));
            Assert.Equal(9, appearance.GetProperty("outfitRawWords").GetArrayLength());
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void InvalidOrUnknownExplicitSelectionFailsBeforeOutputPlanWrites()
    {
        var root = Path.Combine(Path.GetTempPath(), "zodiac-outfit-invalid-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var bank = ZodiacCorpus.Bank(ZodiacCorpus.MinimalModel(), ZodiacCorpus.MinimalModel());
            var input = Path.Combine(root, "model_00.s3d");
            File.WriteAllBytes(input, bank);
            var output = Path.Combine(root, "export");
            Assert.Equal(1, ZodiacModelCommand.Execute(input, output, outfitIndex: 36, token: TestContext.Current.CancellationToken));
            Assert.Equal(1, ZodiacModelCommand.Execute(input, output, boardIndex: -1, token: TestContext.Current.CancellationToken));
            Assert.Equal(1, ZodiacModelCommand.Execute(input, output, outfitIndex: 0, token: TestContext.Current.CancellationToken));
            Assert.Equal(1, ZodiacModelCommand.Execute(input, output, 1, boardIndex: 1, token: TestContext.Current.CancellationToken));
            Assert.False(Directory.Exists(output));
            Assert.Equal(bank, File.ReadAllBytes(input));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}