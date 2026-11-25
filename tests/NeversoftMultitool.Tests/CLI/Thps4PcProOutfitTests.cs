// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;
using SharpGLTF.Schema2;
using SixLabors.ImageSharp.PixelFormats;
using Image = SixLabors.ImageSharp.Image;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.CLI;

public sealed class Thps4PcProOutfitTests(TestPaths paths)
{
    [CorpusFact]
    public void RetailShopFindsTheProsWithSupportedPosesAndTheirSelectedAccessories()
    {
        var catalog = Thps4PcSkaterCatalog.Find(FindInstall(), TestContext.Current.CancellationToken);
        Assert.NotNull(catalog);
        var rows = catalog.Entries.ToDictionary(entry => entry.Id);
        string[] regular = ["burnquist", "campbell", "glifberg", "hawk", "koston", "lasek", "margera",
            "mullen", "muska", "reynolds", "rowley", "steamer", "thomas"];
        Assert.All(regular, id => Assert.True(rows.ContainsKey(id), id));
        Assert.Contains(rows["burnquist"].Parts, part => part.Slot == "glasses");
        Assert.Contains(rows["campbell"].Parts, part => part.Slot == "hat");
        Assert.Contains(rows["koston"].Parts, part => part.Slot == "accessories");
        Assert.Equal("StandIdleA", rows["steamer"].IdleName);
        Assert.Equal("StandIdleA", rows["rowley"].IdleName);
        Assert.Equal("Idle_Hawk", rows["burnquist"].IdleName);
        Assert.Equal("Idle_Campbell", rows["lasek"].IdleName);
        Assert.Contains(rows["vallely"].Artwork, art => art.Slot == "body");
    }

    [CorpusFact]
    public void CampbellsCapKeepsTheDrawnDictionaryImageWhenTheGenericSourceIsAbsent()
    {
        var token = TestContext.Current.CancellationToken;
        var catalog = Thps4PcSkaterCatalog.Find(FindInstall(), token);
        Assert.NotNull(catalog);
        var entry = Assert.Single(catalog.Entries, row => row.Id == "campbell");
        var cap = Assert.Single(entry.Parts, part => part.Slot == "hat");
        Assert.DoesNotContain(entry.Artwork, swap => swap.Slot == cap.Slot);
        var dictionary = Thps4PcDatTextureFile.Parse(cap.TexturePath);
        var embeddedCap = Assert.Single(dictionary.Textures, t => t.Checksum == 0x96A0AE48);
        Assert.NotNull(embeddedCap.Pixels);
        var model = Thps4PcSkaterModel.Load(entry, token);
        Assert.True(XbxShopSkaterSceneAdapter.TryAdapt(model, entry.Id, out var scene, out var reason, token), reason);
        var material = Assert.Single(scene.Materials, m => m.Name == Name("hat", 0x6106E370));
        Assert.NotNull(material.Texture);
        using var image = Image.Load<Rgba32>(scene.Images[material.Texture.Value.ImageIndex].CopyContent());
        Assert.Equal((64, 64), (image.Width, image.Height));
        var pixels = new byte[embeddedCap.Pixels.Length];
        image.CopyPixelDataTo(pixels);
        Assert.True(pixels.AsSpan().SequenceEqual(embeddedCap.Pixels));
    }

    [CorpusFact]
    public async Task TonyHawksStockOutfitAndThreeIndependentImagesReachTheSavedSkin()
    {
        var install = FindInstall();
        var temp = Directory.CreateTempSubdirectory("nmt-thps4-hawk-");
        try
        {
            using var log = new StringWriter();
            var command = Program.BuildRootCommand().Parse(["mesh", "skater", install, "HAWK", "-o", temp.FullName]);
            Assert.Empty(command.Errors);
            var code = await command.InvokeAsync(new InvocationConfiguration { Output = log, Error = log },
                TestContext.Current.CancellationToken);
            Assert.True(code == 0, log.ToString());
            var glb = ModelRoot.Load(Path.Combine(temp.FullName, "hawk.glb"));
            Assert.Equal("Idle_Hawk", Assert.Single(glb.LogicalAnimations).Name);
            var primitives = glb.LogicalMeshes.SelectMany(mesh => mesh.Primitives).ToArray();
            var counts = primitives.GroupBy(p => p.Material!.Name.Split("__", 2)[0])
                .ToDictionary(g => g.Key, g => g.Sum(p => p.GetTriangleIndices().Count()));
            // Independently counted from the original strips after applying the six selected CAS files.
            Assert.Equal(6, counts.Count);
            Assert.Equal(590, counts["body"]);
            Assert.Equal(672, counts["head"]);
            Assert.Equal(746, counts["torso"]);
            Assert.Equal(546, counts["legs"]);
            Assert.Equal(376, counts["shoes"]);
            Assert.Equal(462, counts["board"]);
            Assert.All(primitives, p => Assert.NotNull(p.GetVertexAccessor("WEIGHTS_0")));
            Check("legs", 0xC4620F5F, "skater_m/CS_NH_hawk_alt_pantsimg.dat");
            Check("board", 0x294C84FF, "Boards/HawkB01img.dat");
            Check("board", 0x8748C48C, "Boards/HawkG01img.dat");

            void Check(string slot, uint nativeMaterial, string sourceImage)
            {
                var mat = Assert.Single(glb.LogicalMaterials, m => m.Name == Name(slot, nativeMaterial));
                var image = mat.FindChannel("BaseColor")?.Texture?.PrimaryImage;
                Assert.NotNull(image);
                MatchRetailPixels(install, sourceImage, image.Content.Content.ToArray());
            }
        }
        finally
        {
            temp.Delete(true);
        }
    }

    [CorpusFact]
    public void BamsHeadOptionReplacesTheBodyTextureAndHisShoesAndPantsKeepTheirOwnArtwork()
    {
        var install = FindInstall();
        var token = TestContext.Current.CancellationToken;
        var catalog = Thps4PcSkaterCatalog.Find(install, token);
        Assert.NotNull(catalog);
        var entry = Assert.Single(catalog.Entries, row => row.Id == "margera");
        var actor = Thps4PcSkaterModel.Load(entry, token);
        Assert.True(XbxShopSkaterSceneAdapter.TryAdapt(actor, entry.Id, out var scene, out var reason, token), reason);
        Assert.Equal("Idle_Bam", Assert.Single(scene.Animations).Name);
        var binding = Assert.Single(entry.Artwork, row => row.TextureChecksum == 0xF6663E94);
        Assert.Equal("body", binding.Slot);
        Check("body", 0xB9A5E7C4, "skater_m/CS_NH_Margera_torsoimg.dat");
        Check("legs", 0xC4620F5F, "skater_m/CS_NH_Margera_pantsimg.dat");
        Check("shoes", 0xCC4B9861, "skater_m/CS_NH_Margera_shoeimg.dat");

        void Check(string slot, uint nativeMaterial, string image)
        {
            var mat = Assert.Single(scene.Materials, m => m.Name == Name(slot, nativeMaterial));
            Assert.NotNull(mat.Texture);
            MatchRetailPixels(install, image, scene.Images[mat.Texture.Value.ImageIndex].CopyContent());
        }
    }

    [CorpusFact]
    public void KostonsShirtLogosUseTheSecondCoordinateSetAtTheirRetailPositions()
    {
        var token = TestContext.Current.CancellationToken;
        var catalog = Thps4PcSkaterCatalog.Find(FindInstall(), token);
        Assert.NotNull(catalog);
        var entry = Assert.Single(catalog.Entries, row => row.Id == "koston");
        var model = Thps4PcSkaterModel.Load(entry, token);
        Assert.True(XbxShopSkaterSceneAdapter.TryAdapt(model, entry.Id, out var scene, out var reason, token), reason);
        Check(0x17D8D0B2, 53, 91, new Rgba32(18, 18, 16, 255));
        Check(0x17D8D0AA, 114, 106, new Rgba32(19, 21, 19, 255));

        void Check(uint key, int x, int y, Rgba32 expected)
        {
            var material = Assert.Single(scene.Materials, m => m.Name == Name("torso", key));
            Assert.NotNull(material.Texture);
            AssertTexel(scene.Images[material.Texture.Value.ImageIndex].CopyContent(), x, y, expected);
            if (key != 0x17D8D0B2)
            {
                return;
            }

            var original = new Vector3(-2.625f, 60.5625f, 2.4375f);
            var draw = scene.Meshes.SelectMany(mesh => mesh.Primitives)
                .First(p => p.MaterialIndex is int index && scene.Materials[index] == material &&
                            p.Vertices.Any(v => v.Position == original));
            var v = Enumerable.Range(0, draw.Vertices.Count).First(i => draw.Vertices[i].Position == original);
            var extra = Assert.Single(draw.AdditionalTextureCoordinates);
            Assert.InRange(Vector2.Distance(new(.419726f, .853783f), draw.Vertices[v].TexCoord), 0, .00001f);
            Assert.InRange(Vector2.Distance(new(.325267f, .923184f), extra.Values[v]), 0, .00001f);
        }
    }

    [CorpusFact]
    public async Task ThomasChestRetainsDifferentTattooColorsOnFacesSharingTheSameBaseTexel()
    {
        var install = FindInstall();
        var temp = Directory.CreateTempSubdirectory("nmt-thps4-thomas-");
        try
        {
            using var log = new StringWriter();
            var command = Program.BuildRootCommand().Parse(["mesh", "skater", install, "thomas", "-o", temp.FullName]);
            Assert.Empty(command.Errors);
            var code = await command.InvokeAsync(new InvocationConfiguration { Output = log, Error = log },
                TestContext.Current.CancellationToken);
            Assert.True(code == 0, log.ToString());
            var glb = ModelRoot.Load(Path.Combine(temp.FullName, "thomas.glb"));
            var chest = glb.LogicalMeshes.SelectMany(m => m.Primitives)
                .Where(p => p.Material!.Name.StartsWith(Name("body", 0xB9A5E7BC), StringComparison.Ordinal)).ToArray();
            CheckFace([new(-4.0625f, 49.4375f, 4.375f), new(-1.875f, 45.0625f, 4.6875f),
                new(-4.1875f, 45.3125f, 4.3125f)], new(176, 131, 110, 255));
            CheckFace([new(4.1875f, 45.3125f, 4.3125f), new(4.0625f, 49.4375f, 4.375f),
                new(1.875f, 45.0625f, 4.6875f)], new(101, 97, 95, 255));

            void CheckFace(Vector3[] corners, Rgba32 expected)
            {
                var draw = Assert.Single(chest, p =>
                {
                    var v = p.GetVertexAccessor("POSITION").AsVector3Array();
                    return p.GetTriangleIndices().Any(f => corners.Contains(v[f.Item1]) &&
                        corners.Contains(v[f.Item2]) && corners.Contains(v[f.Item3]));
                });
                Assert.NotNull(draw.GetVertexAccessor("TEXCOORD_1"));
                var image = draw.Material!.FindChannel("BaseColor")!.Value.Texture!.PrimaryImage!;
                AssertTexel(image.Content.Content.ToArray(), 94, 22, expected);
            }
        }
        finally
        {
            temp.Delete(true);
        }
    }

    private static void AssertTexel(byte[] png, int x, int y, Rgba32 expected)
    {
        using var image = Image.Load<Rgba32>(png);
        var actual = image[(int)((x + .5f) * image.Width / 128), (int)((y + .5f) * image.Height / 128)];
        Assert.InRange(Math.Abs(actual.R - expected.R), 0, 1);
        Assert.InRange(Math.Abs(actual.G - expected.G), 0, 1);
        Assert.InRange(Math.Abs(actual.B - expected.B), 0, 1);
        Assert.Equal(expected.A, actual.A);
    }

    private static string Name(string slot, uint key) => slot + "__" + (QbChecksum.TryResolve(key) ?? $"mat_{key:X8}");

    private static void MatchRetailPixels(string install, string fileName, byte[] png)
    {
        var path = FileSystemAssetSource.FindRelativeFile(install, "data/textures/" + fileName);
        Assert.NotNull(path);
        var source = Thps4PcDatImageFile.Parse(File.ReadAllBytes(path));
        Assert.True(source.Success, source.ErrorMessage);
        var expected = Assert.Single(source.Textures);
        Assert.NotNull(expected.Pixels);
        using var actual = Image.Load<Rgba32>(png);
        Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
        var pixels = new byte[expected.Pixels.Length];
        actual.CopyPixelDataTo(pixels);
        Assert.True(pixels.AsSpan().SequenceEqual(expected.Pixels), fileName);
    }

    private string FindInstall()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 4 (2003-7-18, PC - Final)", "Skate4.exe");
        Assert.SkipWhen(path is null, "The THPS4 Windows retail installation is unavailable.");
        return Path.GetDirectoryName(path)!;
    }
}
