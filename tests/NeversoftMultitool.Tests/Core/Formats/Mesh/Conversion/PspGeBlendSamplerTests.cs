using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Independent float base-level bilinear projection, not native GE 1/16-texel
///     filtering, byte rounding, mip selection or reference-game appearance parity.
///     Constant-UV cards remove derivatives/minification and expose addressing alone.
/// </summary>
public sealed class PspGeBlendSamplerTests(TestPaths paths)
{
    private static readonly string[] ExpectedTextureSemantics =
    [
        "PSP_TEXTURE_00", "PSP_TEXTURE_01", "PSP_TEXTURE_10", "PSP_TEXTURE_11"
    ];

    private const int Columns = 10;

    private const string InspectAndRenderScript = """
                                                  import bpy
                                                  import json
                                                  import os
                                                  import sys
                                                  import numpy as np
                                                  from mathutils import Vector
                                                  from bpy_extras.object_utils import world_to_camera_view

                                                  blend, report_path, output = sys.argv[sys.argv.index("--") + 1:]
                                                  bpy.ops.wm.open_mainfile(filepath=blend)
                                                  scene = bpy.context.scene
                                                  meshes = [obj for obj in scene.objects if obj.type == "MESH"]
                                                  rows = {}
                                                  centers = {}

                                                  def image_nodes(tree):
                                                      for node in tree.nodes:
                                                          if node.bl_idname == "ShaderNodeTexImage":
                                                              yield node
                                                          elif node.bl_idname == "ShaderNodeGroup" and node.node_tree:
                                                              yield from image_nodes(node.node_tree)

                                                  for obj in meshes:
                                                      material = obj.data.materials[0]
                                                      nt = material.node_tree
                                                      texture = nt.nodes.get("PSP_TEXTURE")
                                                      uv_map = nt.nodes.get("PSP_TEXTURE_UV")
                                                      taps = list(image_nodes(nt))
                                                      image_report = None
                                                      if taps:
                                                          image = taps[0].image
                                                          width, height = image.size
                                                          pixels = np.empty(width * height * 4, dtype=np.float32)
                                                          image.pixels.foreach_get(pixels)
                                                          image_report = {"width": width, "height": height, "alphaMode": image.alpha_mode,
                                                                          "packed": bool(image.packed_file) or len(image.packed_files) > 0,
                                                                          "topDownPixels": pixels.reshape(height, width, 4)[::-1].reshape(-1).tolist()}
                                                      rows[material.name] = {
                                                          "samplerProjection": material.get("neversoft_psp_sampler_projection"),
                                                          "generatedMipsUnapplied": material.get("neversoft_psp_generated_mips_unapplied"),
                                                          "surfaceMethod": material.surface_render_method,
                                                          "metadata": json.loads(material["neversoft_native_metadata"]),
                                                          "textureNodeType": texture.bl_idname if texture else None,
                                                          "uvMap": uv_map.uv_map if uv_map else None,
                                                          "uv": list(obj.data.uv_layers["UVMap"].data[0].uv),
                                                          "taps": [{"name": tap.name, "interpolation": tap.interpolation,
                                                                    "extension": tap.extension, "imageId": str(tap.image.as_pointer())} for tap in taps],
                                                          "image": image_report
                                                      }
                                                      centers[material.name] = obj.matrix_world @ (sum((v.co for v in obj.data.vertices), Vector()) / len(obj.data.vertices))

                                                  for obj in list(scene.objects):
                                                      if obj.type != "MESH":
                                                          bpy.data.objects.remove(obj, do_unlink=True)
                                                  columns = 10
                                                  row_count = (len(meshes) + columns - 1) // columns
                                                  camera_data = bpy.data.cameras.new("SamplerRegressionCamera")
                                                  camera = bpy.data.objects.new("SamplerRegressionCamera", camera_data)
                                                  scene.collection.objects.link(camera)
                                                  center = Vector((columns / 2.0, 0.0, row_count / 2.0))
                                                  camera.location = center + Vector((0, -10, 0))
                                                  camera.rotation_euler = (center - camera.location).to_track_quat("-Z", "Y").to_euler()
                                                  camera_data.type = "ORTHO"
                                                  camera_data.ortho_scale = columns + 0.4
                                                  scene.camera = camera
                                                  scene.render.engine = "BLENDER_EEVEE"
                                                  scene.render.resolution_x = columns * 64
                                                  scene.render.resolution_y = row_count * 64
                                                  scene.render.resolution_percentage = 100
                                                  scene.render.film_transparent = False
                                                  scene.render.image_settings.file_format = "OPEN_EXR"
                                                  scene.render.image_settings.color_mode = "RGBA"
                                                  scene.render.image_settings.color_depth = "32"
                                                  scene.render.image_settings.exr_codec = "ZIP"
                                                  scene.view_settings.view_transform = "Standard"
                                                  scene.view_settings.look = "None"
                                                  scene.view_settings.exposure = 0
                                                  scene.view_settings.gamma = 1
                                                  world = bpy.data.worlds.new("SamplerRegressionWorld")
                                                  world.use_nodes = True
                                                  scene.world = world
                                                  background = world.node_tree.nodes.get("Background")
                                                  background.inputs["Strength"].default_value = 1
                                                  for name, value in (("black", 0.0), ("gray", 0.5)):
                                                      background.inputs["Color"].default_value = (value, value, value, 1.0)
                                                      scene.render.filepath = os.path.join(output, name + ".exr")
                                                      bpy.ops.render.render(write_still=True)
                                                      image = bpy.data.images.load(scene.render.filepath, check_existing=False)
                                                      width, height = image.size
                                                      pixels = np.empty(width * height * 4, dtype=np.float32)
                                                      image.pixels.foreach_get(pixels)
                                                      pixels = pixels.reshape(height, width, 4)
                                                      for material, center in centers.items():
                                                          uv = world_to_camera_view(scene, camera, center)
                                                          x = round(uv.x * width - 0.5)
                                                          y = round(uv.y * height - 0.5)
                                                          assert 4 <= x < width - 4 and 4 <= y < height - 4, (material, x, y)
                                                          rows[material][name] = pixels[y-3:y+4, x-3:x+4].mean(axis=(0, 1)).tolist()
                                                      bpy.data.images.remove(image)
                                                  with open(report_path, "w", encoding="utf-8") as report:
                                                      json.dump({"version": bpy.app.version_string, "engine": scene.render.engine, "materials": rows}, report, indent=2)
                                                  """;

    [Fact]
    public async Task Blender51_MixedAxisBilinearMatchesIndependentFourTapColorAndAlpha()
    {
        var helper = Environment.GetEnvironmentVariable("NEVERSOFT_BLENDER_HELPER");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(helper) || !File.Exists(helper),
            "Set NEVERSOFT_BLENDER_HELPER to Blender 5.1 for the actual mixed-axis sampling regression.");
        var output = Path.Combine(FindOutputRoot(), "psp-ge-blend-sampler-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        var cases = Cases();
        var document = CreateDocument(cases);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(8));
        var result = ModelExportService.Export(document, new MeshExportRequest
        {
            OutputDirectory = output,
            Format = MeshOutputFormat.Blend,
            BlenderHelperPath = helper,
            CancellationToken = timeout.Token
        });
        var blend = Assert.Single(result.OutputPaths);
        var script = Path.Combine(output, "inspect_and_render_sampler.py");
        var report = Path.Combine(output, "sampler.json");
        await File.WriteAllTextAsync(script, InspectAndRenderScript, timeout.Token);
        await RunBlender(helper, blend, script, report, output, timeout.Token);
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(report, timeout.Token));
        Assert.StartsWith("5.1", json.RootElement.GetProperty("version").GetString());
        Assert.Equal("BLENDER_EEVEE", json.RootElement.GetProperty("engine").GetString());
        var rows = json.RootElement.GetProperty("materials");
        Assert.Equal(cases.Count, rows.EnumerateObject().Count());
        for (var index = 0; index < cases.Count; index++)
        {
            var item = cases[index];
            var row = rows.GetProperty(item.Name);
            AssertMaterial(row, item, index);
            var sampled = item.Texture is { } texture
                ? Sample(texture, item.Uv, item.RepeatU, item.RepeatV)
                : Vector4.One;
            var rgb = new Vector3(sampled.X, sampled.Y, sampled.Z) * SamplerCase.VertexRgb * SamplerCase.BaseRgb;
            var alpha = sampled.W * (item.VertexAlpha / 255f) * item.BaseAlpha;
            var coverage = item.Mode switch
            {
                ModelAlphaMode.Opaque => 1f,
                ModelAlphaMode.Mask => alpha >= item.Cutoff ? 1f : 0f,
                _ => alpha
            };
            var black = Vector(row.GetProperty("black"));
            var gray = Vector(row.GetProperty("gray"));
            AssertVector(black, rgb * coverage, 0.015f, item.Name + " black RGB");
            AssertVector(gray, rgb * coverage + new Vector3(0.5f * (1 - coverage)),
                0.015f, item.Name + " gray RGB");
            // Background subtraction measures coverage independently of source
            // color. A color-only interpolation with wrong alpha cannot pass.
            var uncovered = (gray - black) / 0.5f;
            var measuredCoverage = 1f - (uncovered.X + uncovered.Y + uncovered.Z) / 3f;
            Assert.True(MathF.Abs(measuredCoverage - coverage) < 0.02f,
                $"{item.Name}: independent coverage expected {coverage}, rendered {measuredCoverage}.");
            Assert.InRange(row.GetProperty("black")[3].GetSingle(), 0.999f, 1.001f);
            Assert.InRange(row.GetProperty("gray")[3].GetSingle(), 0.999f, 1.001f);
        }
    }

    private static List<SamplerCase> Cases()
    {
        const float epsilon = 1f / 4096;
        var result = new List<SamplerCase>();
        var square = TextureSpec.Create(4, 4);
        // Repeat phase includes negative values and both integer seams at
        // exactly/just either side of the seam. Clamp includes outside edges
        // and a corner where both axes need different addressing rules.
        var coordinates = new (float Repeat, float Clamp)[]
        {
            (-1.17f, 0.43f), (-epsilon, 0.43f), (0, 0.43f), (epsilon, 0.43f),
            (1 - epsilon, 0.43f), (1, 0.43f), (1 + epsilon, 0.43f),
            (0.39f, -0.4f), (0.61f, 1.4f), (-0.17f, 1.4f), (0, 0)
        };
        foreach (var repeatU in new[] { true, false })
        {
            for (var index = 0; index < coordinates.Length; index++)
            {
                var pair = coordinates[index];
                var uv = repeatU ? new Vector2(pair.Repeat, pair.Clamp) : new Vector2(pair.Clamp, pair.Repeat);
                AddPair(result, $"square_{(repeatU ? "repeat_u" : "repeat_v")}_{index}", square, uv, repeatU, !repeatU);
            }

            foreach (var thin in new[] { TextureSpec.Create(1, 4), TextureSpec.Create(4, 1) })
            {
                var thinUvs = new[]
                    { new Vector2(-0.2f, -0.3f), new Vector2(0, 0.43f), new Vector2(1 + epsilon, 1.2f) };
                for (var index = 0; index < thinUvs.Length; index++)
                {
                    AddPair(result, $"thin_{thin.Width}x{thin.Height}_{(repeatU ? "repeat_u" : "repeat_v")}_{index}",
                        thin, thinUvs[index], repeatU, !repeatU);
                }
            }

            // The texel at coordinates (1, 2) has authored alpha 128. Equality keeps the card.
            // Alpha below or above the cutoff exercises both discrete outcomes.
            foreach (var cutoff in new[] { 129, 128, 127 })
            {
                result.Add(new SamplerCase($"mask_{(repeatU ? "repeat_u" : "repeat_v")}_{cutoff}", square,
                    new Vector2(0.375f, 0.625f), repeatU, !repeatU, ModelAlphaMode.Mask, Cutoff: cutoff / 255f));
            }
        }

        // Same-wrap paths retain Blender's ordinary image sampler. Their
        // inside/outside controls use the same independent texel oracle.
        foreach (var repeat in new[] { true, false })
        {
            foreach (var (uv, label) in new[]
                     { (new Vector2(-0.19f, 1.14f), "outside"), (new Vector2(0.43f, 0.57f), "inside") })
            {
                AddPair(result, $"same_{repeat}_{label}", square, uv, repeat, repeat);
            }
        }

        result.Add(new SamplerCase("mask_vertex_base_product_pass", square, new Vector2(0.375f, 0.625f),
            true, false, ModelAlphaMode.Mask, 128, 0.5f, 0.1f));
        result.Add(new SamplerCase("mask_vertex_base_product_fail", square, new Vector2(0.375f, 0.625f),
            false, true, ModelAlphaMode.Mask, 128, 0.5f, 0.2f));
        result.Add(new SamplerCase("untextured_opaque", null, new Vector2(-1.2f, 2.3f), true, false,
            ModelAlphaMode.Opaque, 0, 0));
        result.Add(new SamplerCase("untextured_blend", null, new Vector2(-1.2f, 2.3f), false, true,
            ModelAlphaMode.Blend, 128, 0.75f));
        return result;
    }

    private static void AddPair(List<SamplerCase> cases, string name, TextureSpec texture, Vector2 uv, bool repeatU,
        bool repeatV)
    {
        cases.Add(new SamplerCase(name + "_opaque", texture, uv, repeatU, repeatV, ModelAlphaMode.Opaque));
        cases.Add(new SamplerCase(name + "_blend", texture, uv, repeatU, repeatV, ModelAlphaMode.Blend,
            128, 0.75f));
    }

    private static Vector4 Sample(TextureSpec texture, Vector2 uv, bool repeatU, bool repeatV)
    {
        // This is deliberately outside Blender and the production composer:
        // fetch original top-down PNG texels by integer per-axis addressing.
        // Source RGB is 0/255, so either linear or sRGB image decoding gives
        // the same endpoint values. Alpha is independent, unpremultiplied data.
        var x = (double)uv.X * texture.Width - 0.5;
        var y = (double)uv.Y * texture.Height - 0.5;
        var left = (int)Math.Floor(x);
        var top = (int)Math.Floor(y);
        var fx = x - left;
        var fy = y - top;

        Vector4 Fetch(int column, int row)
        {
            static int Address(int value, int count, bool repeat)
            {
                return repeat
                    ? (value % count + count) % count
                    : Math.Clamp(value, 0, count - 1);
            }

            var pixel = texture.Pixels[Address(row, texture.Height, repeatV) * texture.Width
                                       + Address(column, texture.Width, repeatU)];
            return new Vector4(pixel.R, pixel.G, pixel.B, pixel.A) / 255f;
        }

        return Fetch(left, top) * (float)((1 - fx) * (1 - fy))
               + Fetch(left + 1, top) * (float)(fx * (1 - fy))
               + Fetch(left, top + 1) * (float)((1 - fx) * fy)
               + Fetch(left + 1, top + 1) * (float)(fx * fy);
    }

    private static void AssertMaterial(JsonElement row, SamplerCase item, int index)
    {
        var samplerProjection = item switch
        {
            { Mixed: true } => "base_level_bilinear",
            { Texture: not null } => "blender_image_sampler",
            _ => "untextured"
        };
        Assert.Equal(samplerProjection, row.GetProperty("samplerProjection").GetString());
        Assert.Equal(item.Mixed, row.GetProperty("generatedMipsUnapplied").GetBoolean());
        Assert.Equal(item.Mode == ModelAlphaMode.Blend ? "BLENDED" : "DITHERED",
            row.GetProperty("surfaceMethod").GetString());
        Assert.Equal(item.Uv.X, row.GetProperty("uv")[0].GetSingle());
        Assert.InRange(MathF.Abs(1f - item.Uv.Y - row.GetProperty("uv")[1].GetSingle()), 0, 0.000001f);
        var native = Assert.Single(row.GetProperty("metadata").EnumerateArray());
        Assert.Equal("psp_ge_material", native.GetProperty("kind").GetString());
        Assert.Equal(0x6000u + (uint)index, native.GetProperty("checksum").GetUInt32());
        Assert.Equal(item.NativeWrap, native.GetProperty("textureWrap").GetUInt32());
        var taps = row.GetProperty("taps").EnumerateArray().ToArray();
        if (item.Texture == null)
        {
            Assert.Empty(taps);
            Assert.Equal(JsonValueKind.Null, row.GetProperty("image").ValueKind);
            return;
        }

        Assert.Equal(item.Mixed ? "ShaderNodeGroup" : "ShaderNodeTexImage",
            row.GetProperty("textureNodeType").GetString());
        Assert.Equal(item.Mixed ? 4 : 1, taps.Length);
        if (item.Mixed)
        {
            Assert.Equal(ExpectedTextureSemantics,
                taps.Select(tap => tap.GetProperty("name").GetString()).OrderBy(name => name).ToArray());
            Assert.All(taps, tap =>
            {
                Assert.Equal("Closest", tap.GetProperty("interpolation").GetString());
                Assert.Equal("EXTEND", tap.GetProperty("extension").GetString());
            });
            Assert.Equal("UVMap", row.GetProperty("uvMap").GetString());
        }
        else
        {
            Assert.Equal(item.RepeatU ? "REPEAT" : "EXTEND", taps[0].GetProperty("extension").GetString());
        }

        Assert.Single(taps.Select(tap => tap.GetProperty("imageId").GetString()).Distinct());
        var image = row.GetProperty("image");
        Assert.Equal("CHANNEL_PACKED", image.GetProperty("alphaMode").GetString());
        Assert.True(image.GetProperty("packed").GetBoolean());
        Assert.Equal(item.Texture.Width, image.GetProperty("width").GetInt32());
        Assert.Equal(item.Texture.Height, image.GetProperty("height").GetInt32());
        var pixels = image.GetProperty("topDownPixels");
        Assert.Equal(item.Texture.Pixels.Length * 4, pixels.GetArrayLength());
        for (var pixel = 0; pixel < item.Texture.Pixels.Length; pixel++)
        {
            var source = item.Texture.Pixels[pixel];
            var expected = new[] { source.R, source.G, source.B, source.A };
            for (var channel = 0; channel < 4; channel++)
            {
                Assert.InRange(MathF.Abs(pixels[pixel * 4 + channel].GetSingle() - expected[channel] / 255f), 0,
                    0.00001f);
            }
        }
    }

    private static ModelDocument CreateDocument(List<SamplerCase> cases)
    {
        // Generic source intentionally proves that PSP metadata, not a family
        // name shortcut, selects both channel-packed alpha and mixed wrapping.
        var document = new ModelDocument { Name = "psp-mixed-sampler", SourceKind = ModelSourceKind.Generic };
        document.Scenes.Add(new ModelScene { Name = document.Name });
        var textures = new Dictionary<(int Width, int Height, bool U, bool V), int>();
        for (var index = 0; index < cases.Count; index++)
        {
            var item = cases[index];
            var material = new RenderMaterial
            {
                Name = item.Name,
                AlphaMode = item.Mode,
                AlphaCutoff = item.Cutoff,
                BaseColor = new Vector4(SamplerCase.BaseRgb, item.BaseAlpha),
                DoubleSided = false
            };
            if (item.Texture is { } texture)
            {
                var key = (texture.Width, texture.Height, item.RepeatU, item.RepeatV);
                if (!textures.TryGetValue(key, out var textureIndex))
                {
                    textureIndex = document.Textures.Count;
                    textures.Add(key, textureIndex);
                    document.Textures.Add(new ModelTexture
                    {
                        Name = $"asymmetric_{texture.Width}x{texture.Height}_{item.RepeatU}_{item.RepeatV}",
                        PngBytes = texture.Png(),
                        WrapU = item.RepeatU ? ModelTextureWrap.Repeat : ModelTextureWrap.ClampToEdge,
                        WrapV = item.RepeatV ? ModelTextureWrap.Repeat : ModelTextureWrap.ClampToEdge
                    });
                }

                material.TextureIndex = textureIndex;
            }

            var state = new PspGeMaterialInfo(1, item.Texture != null ? 1u : 0u,
                item.Mode == ModelAlphaMode.Blend ? 1u : 0u, item.Mode == ModelAlphaMode.Mask ? 1u : 0u,
                0x100, 0x101, item.NativeWrap, 0xFF0007u | ((uint)MathF.Round(item.Cutoff * 255) << 8),
                0x32, null, null, 0, CullMode: 0, TextureMode: 0, LightingEnable: 0);
            material.NativeMetadata.Add(new PspGeMaterialRenderMetadata(0x6000u + (uint)index, null, state)
            {
                BaseTextureDecoded = item.Texture != null,
                BaseTextureBound = item.Texture != null
            });
            document.Materials.Add(material);
            var x = index % Columns + 0.5f;
            var row = index / Columns;
            var y = row + 0.5f;
            var color = new Vector4(SamplerCase.VertexRgb, item.VertexAlpha / 255f);
            var mesh = new ModelMesh { Name = item.Name };
            mesh.Primitives.Add(new ModelPrimitive
            {
                Name = item.Name,
                MaterialIndex = index,
                Vertices =
                [
                    new ModelVertex(new Vector3(x - 0.42f, y - 0.42f, 0), Vector3.UnitZ, color, item.Uv),
                    new ModelVertex(new Vector3(x + 0.42f, y - 0.42f, 0), Vector3.UnitZ, color, item.Uv),
                    new ModelVertex(new Vector3(x + 0.42f, y + 0.42f, 0), Vector3.UnitZ, color, item.Uv),
                    new ModelVertex(new Vector3(x - 0.42f, y + 0.42f, 0), Vector3.UnitZ, color, item.Uv)
                ],
                Indices = [0, 1, 2, 0, 2, 3]
            });
            document.Nodes.Add(new ModelNode { Name = item.Name, MeshIndex = document.Meshes.Count });
            document.Scenes[0].RootNodeIndices.Add(document.Nodes.Count - 1);
            document.Meshes.Add(mesh);
            document.TriangleCount += 2;
        }

        return document;
    }

    private static Vector3 Vector(JsonElement value)
    {
        return new Vector3(value[0].GetSingle(), value[1].GetSingle(), value[2].GetSingle());
    }

    private static void AssertVector(Vector3 actual, Vector3 expected, float tolerance, string label)
    {
        var error = Vector3.Abs(actual - expected);
        Assert.True(Math.Max(error.X, Math.Max(error.Y, error.Z)) < tolerance,
            $"{label}: expected {expected}, actual {actual}, tolerance {tolerance}.");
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

    private static async Task RunBlender(string helper, string blend, string script, string report, string output,
        CancellationToken cancellationToken)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo(helper)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
        foreach (var argument in new[]
                 {
                     "--background", "--factory-startup", "--python-exit-code", "1", "--python",
                     script, "--", blend, report, output
                 })
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        Assert.True(process.Start());
        var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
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
        await File.WriteAllTextAsync(Path.Combine(output, "blender-render.log"), log, CancellationToken.None);
        Assert.True(process.ExitCode == 0, log);
        Assert.True(File.Exists(report), "Blender did not produce its sampler report.\n" + log);
    }

    private sealed record SamplerCase(
        string Name,
        TextureSpec? Texture,
        Vector2 Uv,
        bool RepeatU,
        bool RepeatV,
        ModelAlphaMode Mode,
        byte VertexAlpha = 255,
        float BaseAlpha = 1,
        float Cutoff = 0.5f)
    {
        internal bool Mixed => Texture != null && RepeatU != RepeatV;
        internal uint NativeWrap => (RepeatU ? 0u : 1u) | (RepeatV ? 0u : 0x100u);
        internal static Vector3 VertexRgb => new(1, 0.75f, 0.5f);
        internal static Vector3 BaseRgb => new(0.75f, 1, 0.5f);
    }

    private sealed record TextureSpec(int Width, int Height, Rgba32[] Pixels)
    {
        internal static TextureSpec Create(int width, int height)
        {
            Rgba32[] square =
            [
                new(255, 0, 0, 0), new(0, 255, 0, 32), new(0, 0, 255, 64), new(255, 255, 0, 255),
                new(0, 255, 255, 192), new(255, 0, 255, 96), new(255, 255, 255, 224), new(0, 0, 0, 16),
                new(255, 255, 0, 64), new(255, 0, 255, 128), new(0, 255, 0, 48), new(0, 255, 255, 192),
                new(0, 0, 255, 255), new(255, 255, 255, 80), new(255, 0, 0, 160), new(0, 0, 0, 240)
            ];
            var pixels = new Rgba32[width * height];
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    pixels[y * width + x] = square[y * 4 + x];
                }
            }

            return new TextureSpec(width, height, pixels);
        }

        internal byte[] Png()
        {
            using var image = new Image<Rgba32>(Width, Height);
            for (var y = 0; y < Height; y++)
            {
                for (var x = 0; x < Width; x++)
                {
                    image[x, y] = Pixels[y * Width + x];
                }
            }

            using var stream = new MemoryStream();
            image.SaveAsPng(stream);
            return stream.ToArray();
        }
    }
}