using System.Diagnostics;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Authored-image retention, not native GE LOD selection or rendered minification parity.</summary>
public sealed class PspGeBlendMipTests(TestPaths paths)
{
    private const string InspectScript = """
                                         import base64
                                         import bpy
                                         import copy
                                         import importlib.util
                                         import json
                                         import sys
                                         import zipfile

                                         blend, report_path, package_path, importer_path = sys.argv[sys.argv.index("--") + 1:]
                                         bpy.ops.wm.open_mainfile(filepath=blend)
                                         images = []
                                         for image in bpy.data.images:
                                             if "neversoft_psp_mip_level" not in image:
                                                 continue
                                             images.append({
                                                 "name": image.name, "size": list(image.size),
                                                 "textureIndex": image["neversoft_psp_texture_index"],
                                                 "level": image["neversoft_psp_mip_level"],
                                                 "alphaMode": image.alpha_mode, "fakeUser": image.use_fake_user,
                                                 "retention": image["neversoft_psp_mip_retention"],
                                                 "nativeLodApplied": bool(image["neversoft_psp_native_lod_applied"]),
                                                 "mapping": json.loads(image.get("neversoft_psp_mip_images", "null")),
                                                 "packedPng": base64.b64encode(bytes(image.packed_file.data)).decode("ascii"),
                                                 "pixels": list(image.pixels)
                                             })
                                         def image_names(tree):
                                             names = set()
                                             for node in tree.nodes:
                                                 if node.type == "TEX_IMAGE" and node.image:
                                                     names.add(node.image.name)
                                                 if node.type == "GROUP" and node.node_tree:
                                                     names.update(image_names(node.node_tree))
                                             return names
                                         psp = []
                                         for name in ("psp_0", "psp_1"):
                                             material = bpy.data.materials[name]
                                             psp.append({
                                                 "retention": material["neversoft_psp_mip_retention"],
                                                 "nativeLodApplied": bool(material["neversoft_psp_native_lod_applied"]),
                                                 "retainedCount": material["neversoft_psp_retained_mip_count"],
                                                 "mapping": json.loads(material["neversoft_psp_mip_images"]),
                                                 "samplerProjection": material["neversoft_psp_sampler_projection"],
                                                 "metadata": json.loads(material["neversoft_native_metadata"]),
                                                 "shaderImages": sorted(image_names(material.node_tree))
                                             })
                                         legacy = bpy.data.materials["legacy"]
                                         legacy_image = bpy.data.images[next(iter(image_names(legacy.node_tree)))]
                                         legacy_row = {
                                             "hasMipMapping": "neversoft_psp_mip_images" in legacy,
                                             "alphaMode": legacy_image.alpha_mode,
                                             "hasPspProperties": any(key.startswith("neversoft_psp_") for key in legacy_image.keys()),
                                             "blackAlpha": float(legacy_image.pixels[3])
                                         }

                                         # Exercise the packaged production parser, not a reimplemented validator.
                                         # All invalid descriptors must reject before any retained images are made.
                                         spec = importlib.util.spec_from_file_location("nsmt_mips", importer_path)
                                         importer = importlib.util.module_from_spec(spec)
                                         spec.loader.exec_module(importer)
                                         with zipfile.ZipFile(package_path) as package:
                                             manifest = json.loads(package.read("manifest.json"))
                                             original = manifest["Textures"][0]
                                             invalid = []
                                             for bad in ([], {}, original["NativePspMipLevels"] * 3):
                                                 item = copy.deepcopy(original)
                                                 item["NativePspMipLevels"] = bad
                                                 invalid.append(item)
                                             for slot, key, value in ((1, "Level", 2), (1, "Width", True), (1, "Width", 3),
                                                                      (1, "Width", 4), (1, "RgbaPath", original["RgbaPath"]),
                                                                      (0, "RgbaPath", original["NativePspMipLevels"][1]["RgbaPath"]),
                                                                      (0, "Width", 8), (1, "Width", None),
                                                                      (1, "RgbaPath", "textures/missing.rgba"),
                                                                      (2, "RgbaPath", manifest["Textures"][2]["RgbaPath"])):
                                                 item = copy.deepcopy(original)
                                                 item["NativePspMipLevels"][slot][key] = value
                                                 invalid.append(item)
                                             before = len(bpy.data.images)
                                             rejected = 0
                                             for item in invalid:
                                                 try:
                                                     importer._retain_psp_mip_images(package, None, item, 99)
                                                 except ValueError:
                                                     rejected += 1
                                                 else:
                                                     raise AssertionError("Malformed authored mip chain was accepted")
                                             assert len(bpy.data.images) == before
                                         with open(report_path, "w", encoding="utf-8") as stream:
                                             json.dump({"version": bpy.app.version_string, "images": images, "pspMaterials": psp,
                                                        "legacy": legacy_row, "rejectedMalformedChains": rejected}, stream)
                                         """;

    [Theory]
    [InlineData(ModelSourceKind.Generic)]
    [InlineData(ModelSourceKind.XbxScene)]
    public void Package_RetainsEveryAuthoredSlotWithoutDuplicatingTheBase(ModelSourceKind sourceKind)
    {
        var document = CreateDocument(sourceKind);
        using var package = Package(document);
        using var archive = new ZipArchive(package, ZipArchiveMode.Read);
        using var manifest = JsonDocument.Parse(Read(archive, "manifest.json"));
        var textures = manifest.RootElement.GetProperty("Textures");
        Assert.Equal(3, textures.GetArrayLength());
        // Two textures deliberately share both their name and base PNG, but
        // their authored lower levels differ. Neither resource can be collapsed.
        for (var textureIndex = 0; textureIndex < 2; textureIndex++)
        {
            var entry = textures[textureIndex];
            var levels = entry.GetProperty("NativePspMipLevels");
            var expected = document.Textures[textureIndex].NativePspMipLevels!;
            Assert.Equal(4, levels.GetArrayLength());
            Assert.Equal(entry.GetProperty("RgbaPath").GetString(), levels[0].GetProperty("RgbaPath").GetString());
            for (var level = 0; level < expected.Count; level++)
            {
                var mip = levels[level];
                Assert.Equal(level, mip.GetProperty("Level").GetInt32());
                Assert.Equal(expected[level].Width, mip.GetProperty("Width").GetInt32());
                Assert.Equal(expected[level].Height, mip.GetProperty("Height").GetInt32());
                var path = mip.GetProperty("RgbaPath").GetString()!;
                Assert.Equal(expected[level].Rgba, Read(archive, path));
                Assert.Single(archive.Entries, candidate => candidate.FullName == path);
            }
        }

        Assert.False(textures[2].TryGetProperty("NativePspMipLevels", out _));
        Assert.Equal(9,
            archive.Entries.Count(entry => entry.FullName.StartsWith("textures/", StringComparison.Ordinal)));
        Assert.NotEqual(textures[0].GetProperty("RgbaPath").GetString(),
            textures[1].GetProperty("RgbaPath").GetString());
        using var repeat = Package(document);
        using var repeatedArchive = new ZipArchive(repeat, ZipArchiveMode.Read);
        Assert.Equal(Read(archive, "manifest.json"), Read(repeatedArchive, "manifest.json"));
    }

    [Fact]
    public void Package_RejectsMismatchedBaseInsteadOfReplacingAuthoredPixels()
    {
        var document = CreateDocument(ModelSourceKind.Generic);
        document.Textures[0].NativePspMipLevels =
            [new PspGeMeshTextureMip(4, 2, Pixels(4, 2, 99))];
        Assert.Throws<InvalidDataException>(() => Package(document));
    }

    [Theory]
    [InlineData(ModelSourceKind.Generic)]
    [InlineData(ModelSourceKind.XbxScene)]
    public async Task Blender51_ReopenedPackedImagesPreserveAllMipPixelsAndPortableBaseShader(
        ModelSourceKind sourceKind)
    {
        var helper = Environment.GetEnvironmentVariable("NEVERSOFT_BLENDER_HELPER");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(helper) || !File.Exists(helper),
            "Set NEVERSOFT_BLENDER_HELPER to Blender 5.1 for packed authored-mip save/reopen validation.");
        var output = Path.Combine(FindOutputRoot(),
            "psp-ge-blend-mips-" + sourceKind + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        var document = CreateDocument(sourceKind);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(4));
        var result = ModelExportService.Export(document, new MeshExportRequest
        {
            OutputDirectory = output,
            Format = MeshOutputFormat.Blend,
            BlenderHelperPath = helper,
            CancellationToken = timeout.Token
        });
        var blend = Assert.Single(result.OutputPaths);
        var script = Path.Combine(output, "inspect_authored_mips.py");
        var report = Path.Combine(output, "mips.json");
        var packagePath = Path.Combine(output, "mips.zip");
        using (var package = Package(document))
        {
            await File.WriteAllBytesAsync(packagePath, package.ToArray(), timeout.Token);
        }

        await File.WriteAllTextAsync(script, InspectScript, timeout.Token);
        await RunBlender(helper, script, blend, report, packagePath, output, timeout.Token);
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(report, timeout.Token));
        var root = json.RootElement;
        Assert.StartsWith("5.1", root.GetProperty("version").GetString());
        Assert.Equal(13, root.GetProperty("rejectedMalformedChains").GetInt32());
        var images = root.GetProperty("images");
        Assert.Equal(8, images.GetArrayLength());
        foreach (var image in images.EnumerateArray())
        {
            var textureIndex = image.GetProperty("textureIndex").GetInt32();
            var level = image.GetProperty("level").GetInt32();
            var expected = document.Textures[textureIndex].NativePspMipLevels![level];
            Assert.Equal($"psp_texture_{textureIndex:D4}_mip_{level}", image.GetProperty("name").GetString());
            Assert.Equal([expected.Width, expected.Height],
                image.GetProperty("size").EnumerateArray().Select(v => v.GetInt32()));
            Assert.Equal("CHANNEL_PACKED", image.GetProperty("alphaMode").GetString());
            Assert.Equal("data_only", image.GetProperty("retention").GetString());
            Assert.False(image.GetProperty("nativeLodApplied").GetBoolean());
            Assert.True(image.GetProperty("fakeUser").GetBoolean());
            using var packed =
                Image.Load<Rgba32>(Convert.FromBase64String(image.GetProperty("packedPng").GetString()!));
            Assert.Equal(expected.Width, packed.Width);
            Assert.Equal(expected.Height, packed.Height);
            var packedPixels = new byte[expected.Rgba!.Length];
            packed.CopyPixelDataTo(packedPixels);
            Assert.Equal(expected.Rgba, packedPixels);
            var pixels = image.GetProperty("pixels").EnumerateArray().Select(v => v.GetSingle()).ToArray();
            Assert.Equal(expected.Rgba.Length, pixels.Length);
            for (var y = 0; y < expected.Height; y++)
            {
                for (var x = 0; x < expected.Width * 4; x++)
                {
                    Assert.InRange(MathF.Abs(pixels[(expected.Height - 1 - y) * expected.Width * 4 + x] -
                                         expected.Rgba[y * expected.Width * 4 + x] / 255f), 0, 0.00001f);
                }
            }

            if (level == 0)
            {
                var mapping = image.GetProperty("mapping");
                Assert.Equal(4, mapping.GetArrayLength());
                AssertMapping(mapping, textureIndex, document);
            }
        }

        foreach (var material in root.GetProperty("pspMaterials").EnumerateArray())
        {
            Assert.Equal("data_only", material.GetProperty("retention").GetString());
            Assert.False(material.GetProperty("nativeLodApplied").GetBoolean());
            Assert.Equal(4, material.GetProperty("retainedCount").GetInt32());
            AssertMapping(material.GetProperty("mapping"), 0, document);
            Assert.Equal("base_level_bilinear", material.GetProperty("samplerProjection").GetString());
            Assert.Equal(["psp_texture_0000_mip_0"],
                material.GetProperty("shaderImages").EnumerateArray().Select(v => v.GetString()));
            var native = Assert.Single(material.GetProperty("metadata").EnumerateArray());
            Assert.True(native.GetProperty("nativeMipChainUnapplied").GetBoolean());
        }

        var legacy = root.GetProperty("legacy");
        Assert.False(legacy.GetProperty("hasMipMapping").GetBoolean());
        Assert.NotEqual("CHANNEL_PACKED", legacy.GetProperty("alphaMode").GetString());
        Assert.False(legacy.GetProperty("hasPspProperties").GetBoolean());
        // Preserve the legacy Generic alpha-from-luminance convention, while
        // XbxScene's existing alpha-preserving behavior remains unchanged.
        Assert.InRange(MathF.Abs(legacy.GetProperty("blackAlpha").GetSingle() -
                                 (sourceKind == ModelSourceKind.Generic ? 0f : 1f)), 0, 0.00001f);
    }

    private static void AssertMapping(JsonElement mapping, int textureIndex, ModelDocument document)
    {
        Assert.Equal(4, mapping.GetArrayLength());
        for (var level = 0; level < mapping.GetArrayLength(); level++)
        {
            var expected = document.Textures[textureIndex].NativePspMipLevels![level];
            Assert.Equal(level, mapping[level].GetProperty("level").GetInt32());
            Assert.Equal(expected.Width, mapping[level].GetProperty("width").GetInt32());
            Assert.Equal(expected.Height, mapping[level].GetProperty("height").GetInt32());
            Assert.Equal($"psp_texture_{textureIndex:D4}_mip_{level}", mapping[level].GetProperty("image").GetString());
        }
    }

    private static ModelDocument CreateDocument(ModelSourceKind sourceKind)
    {
        var document = new ModelDocument { Name = "authored-mip-retention", SourceKind = sourceKind };
        for (var index = 0; index < 2; index++)
        {
            PspGeMeshTextureMip[] levels =
            [
                new(4, 2, Pixels(4, 2, 0)), new(2, 1, Pixels(2, 1, 13 + index)),
                new(1, 1, Pixels(1, 1, 27 + index)), new(1, 1, Pixels(1, 1, 63 + index))
            ];
            document.Textures.Add(new ModelTexture
            {
                Name = "shared_name",
                PngBytes = levels[0].GetPngBytes(),
                NativePspMipLevels = levels,
                WrapU = ModelTextureWrap.Repeat,
                WrapV = ModelTextureWrap.ClampToEdge
            });
        }

        var legacyPixels = new byte[] { 0, 0, 0, 255, 255, 255, 255, 255 };
        using (var legacyImage = Image.LoadPixelData<Rgba32>(legacyPixels, 2, 1))
        using (var bytes = new MemoryStream())
        {
            legacyImage.SaveAsPng(bytes);
            document.Textures.Add(new ModelTexture { Name = "legacy", PngBytes = bytes.ToArray() });
        }

        document.Scenes.Add(new ModelScene { Name = document.Name });
        for (var index = 0; index < 3; index++)
        {
            var material = new RenderMaterial
            {
                Name = index < 2 ? $"psp_{index}" : "legacy",
                TextureIndex = index < 2 ? 0 : 2,
                AlphaMode = ModelAlphaMode.Opaque,
                DoubleSided = true
            };
            if (index < 2)
            {
                var state = new PspGeMaterialInfo(0, 1, 0, 0, 0x100, 0x101, 0x100, 0, 0x32, null, null,
                    0, CullMode: 0, TextureMode: 3u << 16, LightingEnable: 0);
                material.NativeMetadata.Add(new PspGeMaterialRenderMetadata(0x5000u + (uint)index, null, state)
                {
                    BaseTextureDecoded = true,
                    BaseTextureBound = true
                });
            }

            document.Materials.Add(material);
            var mesh = new ModelMesh { Name = material.Name };
            mesh.Primitives.Add(new ModelPrimitive
            {
                Name = material.Name,
                MaterialIndex = index,
                Vertices =
                [
                    new ModelVertex(new Vector3(index, 0, 0), Vector3.UnitZ, Vector4.One, Vector2.Zero),
                    new ModelVertex(new Vector3(index + 1, 0, 0), Vector3.UnitZ, Vector4.One, Vector2.UnitX),
                    new ModelVertex(new Vector3(index, 1, 0), Vector3.UnitZ, Vector4.One, Vector2.UnitY)
                ],
                Indices = [0, 1, 2]
            });
            document.Meshes.Add(mesh);
            document.Nodes.Add(new ModelNode { Name = material.Name, MeshIndex = index });
            document.Scenes[0].RootNodeIndices.Add(index);
            document.TriangleCount++;
        }

        return document;
    }

    private static byte[] Pixels(int width, int height, int seed)
    {
        var pixels = new byte[width * height * 4];
        for (var index = 0; index < width * height; index++)
        {
            pixels[index * 4] = (byte)((seed * 3 + index * 37) & 255);
            pixels[index * 4 + 1] = (byte)((seed * 5 + index * 53) & 255);
            pixels[index * 4 + 2] = (byte)((seed * 7 + index * 71) & 255);
            pixels[index * 4 + 3] = (index % 3) switch
            {
                0 => 0,
                1 => 255,
                _ => 128
            };
        }

        return pixels;
    }

    private static MemoryStream Package(ModelDocument document)
    {
        var stream = new MemoryStream();
        BlendPackageWriter.Write(document, stream, "mips.blend");
        stream.Position = 0;
        return stream;
    }

    private static byte[] Read(ZipArchive archive, string path)
    {
        using var stream = archive.GetEntry(path)!.Open();
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }

    private string FindOutputRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory != null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "NeversoftMultitool.slnx")))
            {
                return Path.Combine(directory.FullName, "TestOutput");
            }
        }

        return paths.TestOutputDir ?? Path.Combine(AppContext.BaseDirectory, "TestOutput");
    }

    private static async Task RunBlender(string helper, string script, string blend, string report, string package,
        string output, CancellationToken token)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo(helper)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
        var importer = Path.Combine(AppContext.BaseDirectory, "BlenderExporter", "import_package.py");
        foreach (var argument in new[]
                 {
                     "--background", "--factory-startup", "--python-exit-code", "1", "--python",
                     script, "--", blend, report, package, importer
                 })
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        Assert.True(process.Start());
        var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await process.WaitForExitAsync(token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(true);
            }

            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await process.WaitForExitAsync(cleanup.Token);
            await Task.WhenAll(stdout, stderr).WaitAsync(cleanup.Token);
            throw;
        }

        var log = await stdout + Environment.NewLine + await stderr;
        await File.WriteAllTextAsync(Path.Combine(output, "blender-inspect.log"), log, CancellationToken.None);
        Assert.True(process.ExitCode == 0, log);
        Assert.True(File.Exists(report), log);
    }
}