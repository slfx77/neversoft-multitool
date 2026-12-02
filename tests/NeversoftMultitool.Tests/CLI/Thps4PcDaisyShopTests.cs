// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using SharpGLTF.Schema2;
using Slfx77.Multitool.Core.Models;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.CLI;

public sealed class Thps4PcDaisyShopTests(TestPaths paths)
{
    [CorpusFact]
    public void SelectedShirtAndBananaWheelFollowDaisysStockShopPose()
    {
        var token = TestContext.Current.CancellationToken;
        var catalog = Thps4PcSkaterCatalog.Find(FindInstall(), token);
        Assert.NotNull(catalog);
        var daisy = Assert.Single(catalog.Entries, entry => entry.Id == "jenna");
        Assert.True(daisy.Flipped);
        Assert.Equal("Daisy", daisy.DisplayName);
        Assert.Equal("Idle_JennaPose1", daisy.IdleName);
        Assert.Null(daisy.DeckImagePath);
        Assert.Null(daisy.GriptapeImagePath);
        Assert.NotNull(daisy.BodyShape);
        Assert.Equal(.95f, daisy.BodyShape.ObjectScale);
        var model = Thps4PcSkaterModel.Load(daisy, token);
        Assert.True(XbxShopSkaterSceneAdapter.TryAdapt(model, daisy.Id, out var scene, out var reason, token), reason);
        Assert.Equal(50, Assert.Single(scene.Skins).JointNodeIndices.Count);
        var evaluator = ScenePoseEvaluator.CreateRetainingSourceMaterials(scene, token);
        var pose = evaluator.CreateWorkspace(0, token);
        foreach (var time in new[] { 0f, .5f })
        {
            evaluator.EvaluateClip(pose, 0, time, token);
            // The stock script mirrors this idle. Use human.ske's opposite tracks on the original bind.
            CheckPoint(pose, "torso", 0xE94D4646, new(5.125f, 53.375f, 2.4375f),
                time == 0 ? new(5.186373f, 51.502157f, 9.405303f) : new(5.152092f, 51.472593f, 9.437465f));
            CheckPoint(pose, "board", 0x8A57D773, new(1.4375f, 2.625f, 10.4375f),
                time == 0 ? new(10.718658f, 25.015148f, 11.485335f) : new(10.760115f, 24.979545f, 11.485244f));
        }
    }

    [CorpusFact]
    public void NamedBodyClipsFollowDaisysRetailClausesAndKeepTheMirroredOutfit()
    {
        var token = TestContext.Current.CancellationToken;
        var catalog = Thps4PcSkaterCatalog.Find(FindInstall(), token);
        Assert.NotNull(catalog);
        var daisy = Assert.Single(catalog.Entries, entry => entry.Id == "jenna");
        string[] authored = ["Idle_JennaPose1", "Idle_JennaPoseToBend", "Idle_JennaBend",
            "Idle_JennaBendToPose", "Idle_JennaPose2"];
        Assert.Equal(authored, daisy.ShopClips.Select(clip => clip.Name));
        Assert.All(daisy.ShopClips, clip =>
        {
            Assert.True(clip.Flipped);
            Assert.Equal(clip.Name + "ska.dat", Path.GetFileName(clip.Path), ignoreCase: true);
        });
        Assert.Equal("Idle_JennaPose1", daisy.IdleName);

        var transition = Thps4PcSkaterModel.Load(daisy, token, "idle_jennaposetobend");
        Assert.Equal("Idle_JennaPoseToBend", Assert.Single(transition.Animations).Name);
        var metadata = Assert.Single(transition.NativeMetadata.OfType<Thps4PcSkaterMetadata>());
        Assert.True(metadata.Flipped);
        Assert.InRange(metadata.IdleDurationSeconds, 4.333f, 4.334f);
        Assert.True(XbxShopSkaterSceneAdapter.TryAdapt(transition, daisy.Id, out var scene, out var reason, token), reason);
        Assert.Equal(50, Assert.Single(scene.Skins).JointNodeIndices.Count);
        var evaluator = ScenePoseEvaluator.CreateRetainingSourceMaterials(scene, token);
        var pose = evaluator.CreateWorkspace(0, token);
        evaluator.EvaluateClip(pose, 0, .5f, token);
        CheckPoint(pose, "torso", 0xE94D4646, new(5.125f, 53.375f, 2.4375f), new(5.934973f, 55.14623f, 9.579685f));
        CheckPoint(pose, "board", 0x8A57D773, new(1.4375f, 2.625f, 10.4375f), new(16.54166f, 39.163254f, 17.50514f));
        // The similarly named file exists but the shop's exact actor arm does not call it.
        Assert.Throws<InvalidDataException>(() => Thps4PcSkaterModel.Load(daisy, token, "Idle_Jenna1"));

        var caballero = Assert.Single(catalog.Entries, entry => entry.Id == "caballero");
        Assert.NotNull(caballero.Prop);
        Assert.Empty(caballero.ShopClips);
        Assert.Throws<InvalidDataException>(() => Thps4PcSkaterModel.Load(caballero, token, caballero.IdleName));
    }

    [CorpusFact]
    public async Task SavedShopOutfitContainsAllFivePartsAndRemovesOnlyTheCoveredBodyFaces()
    {
        var token = TestContext.Current.CancellationToken;
        var install = FindInstall();
        var output = Directory.CreateTempSubdirectory("nmt-daisy-shop-");
        try
        {
            using var log = new StringWriter();
            var parsed = Program.BuildRootCommand().Parse(["mesh", "skater", install, "jenna", "-o", output.FullName]);
            Assert.Empty(parsed.Errors);
            Assert.Equal(0, await parsed.InvokeAsync(new InvocationConfiguration { Output = log, Error = log }, token));
            var file = ModelRoot.Load(Path.Combine(output.FullName, "jenna.glb"));
            Assert.Equal("Idle_JennaPose1", Assert.Single(file.LogicalAnimations).Name);
            var draws = file.LogicalMeshes.SelectMany(mesh => mesh.Primitives).ToList();
            var counts = draws.GroupBy(p => p.Material!.Name.Split("__", 2)[0])
                .ToDictionary(group => group.Key, group => group.Sum(p => p.GetTriangleIndices().Count()));
            // Counted independently from the original strips and the shorts' 0x40 mask.
            Assert.Equal(5, counts.Count);
            Assert.Equal(3039, counts["body"]);
            Assert.Equal(170, counts["legs"]);
            Assert.Equal(117, counts["torso"]);
            Assert.Equal(256, counts["shoes"]);
            Assert.Equal(468, counts["board"]);
            var covered = Assert.Single(draws, p => p.Material!.Name == MaterialName("body", 0xE55C98B3));
            Assert.Equal(598, covered.GetTriangleIndices().Count());
            var positions = covered.GetVertexAccessor("POSITION").AsVector3Array();
            var faces = covered.GetTriangleIndices().Select(face =>
                (positions[face.Item1], positions[face.Item2], positions[face.Item3])).ToArray();
            // Neighboring original strip windows 88 and 89 share this edge. Only window 89 is masked.
            Vector3 edgeA = new(-3.0625f, 40.5f, 4.875f), edgeB = new(-5.25f, 40.5625f, 4.75f);
            Assert.Contains(faces, face => Contains(face, edgeA, edgeB, new(-6.125f, 36.9375f, 4.9375f)));
            Assert.DoesNotContain(faces, face => Contains(face, edgeA, edgeB, new(-4.6875f, 42.6875f, 4.5f)));
            Assert.All(draws, p => Assert.NotNull(p.Material!.FindChannel("BaseColor")?.Texture?.PrimaryImage));
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }

    private static bool Contains((Vector3 A, Vector3 B, Vector3 C) face, Vector3 a, Vector3 b, Vector3 c)
    {
        bool Has(Vector3 point) => face.A == point || face.B == point || face.C == point;
        return Has(a) && Has(b) && Has(c);
    }

    private static void CheckPoint(ScenePoseWorkspace pose, string part, uint material, Vector3 bind, Vector3 expected)
    {
        var name = MaterialName(part, material);
        for (var index = 0; index < pose.Instances.Count; index++)
        {
            var instance = pose.Instances[index];
            var draw = pose.Document.Meshes[instance.MeshIndex].Primitives[instance.PrimitiveIndex];
            if (draw.MaterialIndex is not int slot || pose.Document.Materials[slot].Name != name) continue;
            for (var vertex = 0; vertex < draw.Vertices.Count; vertex++)
            {
                if (draw.Vertices[vertex].Position != bind) continue;
                var actual = pose.GetWorldPositions(index).Span[vertex];
                Assert.True(Vector3.Distance(actual, expected) < .005f, $"{name} at {bind}: expected {expected}, got {actual}.");
                return;
            }
        }
        Assert.Fail($"Daisy's {name} draw is missing vertex {bind}.");
    }

    private static string MaterialName(string part, uint key) => part + "__" + (QbChecksum.TryResolve(key) ?? $"mat_{key:X8}");

    private string FindInstall()
    {
        var exe = paths.FindSampleFile("Tony Hawk's Pro Skater 4 (2003-7-18, PC - Final)", "Skate4.exe");
        Assert.SkipWhen(exe == null, "The THPS4 Windows retail installation is unavailable.");
        return Path.GetDirectoryName(exe)!;
    }
}
