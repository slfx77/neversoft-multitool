using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Headless Blender projection parity, not native GE lighting or byte-rounded
///     alpha emulation. Actual Eevee pixels must obey the IR alpha equation; node
///     wiring alone cannot establish that Blender's selected render method uses it.
/// </summary>
public sealed class PspGeBlendAlphaTests(TestPaths paths)
{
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
                                                  for obj in meshes:
                                                      material = obj.data.materials[0]
                                                      nt = material.node_tree
                                                      texture = nt.nodes.get("PSP_TEXTURE")
                                                      alpha = nt.nodes.get("PSP_BASE_ALPHA")
                                                      test = nt.nodes.get("PSP_ALPHA_TEST")
                                                      layer = obj.data.color_attributes.get("Color")
                                                      rows[material.name] = {
                                                          "cull": material.use_backface_culling,
                                                          "surfaceMethod": material.surface_render_method,
                                                          "projection": material.get("neversoft_psp_alpha_projection"),
                                                          "alphaTestProjection": material.get("neversoft_psp_alpha_test_projection"),
                                                          "metadata": json.loads(material["neversoft_native_metadata"]),
                                                          "imageAlpha": float(texture.image.pixels[3]) if texture else None,
                                                          "vertexColor": list(layer.data[0].color),
                                                          "baseAlphaFactor": float(alpha.inputs[1].default_value) if alpha else None,
                                                          "cutoff": float(test.inputs[1].default_value) if test else None,
                                                          "nodeTypes": {node.name: node.bl_idname for node in nt.nodes},
                                                          "operations": {node.name: node.operation for node in nt.nodes if hasattr(node, "operation")},
                                                          "links": [[link.from_node.name, link.from_socket.name, link.to_node.name,
                                                                     list(link.to_node.inputs).index(link.to_socket)] for link in nt.links]
                                                      }
                                                      centers[material.name] = obj.matrix_world @ (sum((v.co for v in obj.data.vertices), Vector()) / len(obj.data.vertices))

                                                  for obj in list(scene.objects):
                                                      if obj.type != "MESH":
                                                          bpy.data.objects.remove(obj, do_unlink=True)
                                                  camera_data = bpy.data.cameras.new("AlphaRegressionCamera")
                                                  camera = bpy.data.objects.new("AlphaRegressionCamera", camera_data)
                                                  scene.collection.objects.link(camera)
                                                  row_count = (len(meshes) + 5) // 6
                                                  center_z = row_count / 2.0
                                                  camera.location = (3.0, -10.0, center_z)
                                                  camera.rotation_euler = (Vector((3.0, 0.0, center_z)) - camera.location).to_track_quat("-Z", "Y").to_euler()
                                                  camera_data.type = "ORTHO"
                                                  camera_data.ortho_scale = 6.4
                                                  scene.camera = camera
                                                  scene.render.engine = "BLENDER_EEVEE"
                                                  scene.render.resolution_x = 384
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
                                                  world = bpy.data.worlds.new("AlphaRegressionWorld")
                                                  world.use_nodes = True
                                                  scene.world = world
                                                  background = world.node_tree.nodes.get("Background")
                                                  background.inputs["Strength"].default_value = 1
                                                  scene.view_layers[0].use_pass_z = False
                                                  for name, value in (("black", 0.0), ("gray", 0.25)):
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

    [Theory]
    [InlineData(ModelSourceKind.XbxScene)]
    [InlineData(ModelSourceKind.Generic)]
    public async Task Blender51_PspAlphaProjectionMatchesShaderWiringAndRenderedCoverage(ModelSourceKind kind)
    {
        var helper = Environment.GetEnvironmentVariable("NEVERSOFT_BLENDER_HELPER");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(helper) || !File.Exists(helper),
            "Set NEVERSOFT_BLENDER_HELPER to Blender 5.1's blender.exe for the real alpha render regression.");
        var output = Path.Combine(FindOutputRoot(), "psp-ge-blend-alpha-" + kind + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        var cases = Cases();
        var document = CreateDocument(kind, cases);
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
        var script = Path.Combine(output, "inspect_and_render_alpha.py");
        var report = Path.Combine(output, "alpha.json");
        await File.WriteAllTextAsync(script, InspectAndRenderScript, timeout.Token);
        await RunBlender(helper, blend, script, report, output, timeout.Token);
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(report, timeout.Token));
        Assert.StartsWith("5.1", json.RootElement.GetProperty("version").GetString());
        Assert.Equal("BLENDER_EEVEE", json.RootElement.GetProperty("engine").GetString());
        var rows = json.RootElement.GetProperty("materials");
        Assert.Equal(cases.Length, rows.EnumerateObject().Count());
        for (var index = 0; index < cases.Length; index++)
        {
            var item = cases[index];
            var row = rows.GetProperty(item.Name);
            AssertWiring(row, item);
            Assert.Equal(index % 2 == 0, row.GetProperty("cull").GetBoolean());
            Assert.Equal("material_texture_vertex_product", row.GetProperty("projection").GetString());
            var alphaTestProjection = item switch
            {
                { BlendTestCutoff: not null } => "gequal_float_before_blend",
                { Mode: ModelAlphaMode.Mask } => "normalized_mask",
                _ => "none"
            };
            Assert.Equal(alphaTestProjection, row.GetProperty("alphaTestProjection").GetString());
            var native = Assert.Single(row.GetProperty("metadata").EnumerateArray());
            Assert.Equal("psp_ge_material", native.GetProperty("kind").GetString());
            Assert.Equal(0x5000u + (uint)index, native.GetProperty("checksum").GetUInt32());
            Assert.Equal(item.AlphaTestEnabled ? 1u : 0u, native.GetProperty("alphaTestEnable").GetUInt32());
            Assert.Equal(item.NativeAlphaTest, native.GetProperty("alphaTest").GetUInt32());
            Assert.Equal(0x100u, native.GetProperty("textureFunction").GetUInt32());
            if (item.TextureAlpha is { } textureAlpha)
            {
                Assert.InRange(MathF.Abs(row.GetProperty("imageAlpha").GetSingle() - textureAlpha / 255f), 0, 0.00001f);
            }
            else
            {
                Assert.Equal(JsonValueKind.Null, row.GetProperty("imageAlpha").ValueKind);
            }

            Assert.InRange(MathF.Abs(row.GetProperty("vertexColor")[3].GetSingle() - item.VertexAlpha / 255f),
                0, 0.00001f);

            if (item.ColoredTexture)
            {
                continue; // independently checked against its identical-texture control below
            }

            var rgb = item.VertexRgb * item.BaseRgb;
            var alpha = item.VertexAlpha / 255f * item.BaseAlpha * (item.TextureAlpha / 255f ?? 1f);
            var coverage = item.Mode switch
            {
                ModelAlphaMode.Opaque => 1f,
                ModelAlphaMode.Mask => alpha >= item.Cutoff ? 1f : 0f,
                _ => item.BlendTestCutoff is { } cutoff && alpha < cutoff ? 0f : alpha
            };
            foreach (var (name, background) in new[] { ("black", 0f), ("gray", 0.25f) })
            {
                var expected = rgb * coverage + new Vector3(background * (1f - coverage));
                AssertPixel(row.GetProperty(name), expected, item.Name + " on " + name);
            }
        }

        // The identical colored texture is the reference here, avoiding a
        // circular assumption about Blender's image color-space conversion.
        // Only source RGB modulation changes, never its alpha or luminance.
        var control = Vector(rows.GetProperty("rgb_texture_control").GetProperty("black"));
        var modulation = cases.Single(item => item.Name == "rgb_texture_modulated");
        AssertPixel(rows.GetProperty(modulation.Name).GetProperty("black"),
            control * modulation.VertexRgb * modulation.BaseRgb, "colored texture RGB product");
    }

    private static AlphaCase[] Cases()
    {
        return
        [
            new AlphaCase("opaque_all_alpha_zero", ModelAlphaMode.Opaque, 0, 0, 0),
            new AlphaCase("opaque_partial_alpha", ModelAlphaMode.Opaque, 128, 128, 0.25f),
            new AlphaCase("blend_texture_zero", ModelAlphaMode.Blend, 0, 255),
            new AlphaCase("blend_texture_quarter", ModelAlphaMode.Blend, 64, 255),
            new AlphaCase("blend_texture_half", ModelAlphaMode.Blend, 128, 255),
            new AlphaCase("blend_texture_full", ModelAlphaMode.Blend, 255, 255),
            new AlphaCase("blend_texture_vertex", ModelAlphaMode.Blend, 128, 128),
            new AlphaCase("blend_all_three_factors", ModelAlphaMode.Blend, 128, 128, 0.5f),
            new AlphaCase("blend_untextured_vertex", ModelAlphaMode.Blend, null, 128, 0.5f),
            new AlphaCase("mask_texture_below_2", ModelAlphaMode.Mask, 1, 255, Cutoff: 2 / 255f),
            new AlphaCase("mask_texture_equal_2", ModelAlphaMode.Mask, 2, 255, Cutoff: 2 / 255f),
            new AlphaCase("mask_texture_above_2", ModelAlphaMode.Mask, 3, 255, Cutoff: 2 / 255f),
            new AlphaCase("mask_vertex_below_2", ModelAlphaMode.Mask, null, 1, Cutoff: 2 / 255f),
            new AlphaCase("mask_vertex_equal_2", ModelAlphaMode.Mask, null, 2, Cutoff: 2 / 255f),
            new AlphaCase("mask_vertex_above_2", ModelAlphaMode.Mask, null, 3, Cutoff: 2 / 255f),
            new AlphaCase("mask_product_below_128", ModelAlphaMode.Mask, 255, 127, Cutoff: 128 / 255f),
            new AlphaCase("mask_product_equal_128", ModelAlphaMode.Mask, 255, 128, Cutoff: 128 / 255f),
            new AlphaCase("mask_product_above_128", ModelAlphaMode.Mask, 255, 129, Cutoff: 128 / 255f),
            new AlphaCase("rgb_white_texture_modulated", ModelAlphaMode.Opaque, 255, 0,
                VertexColor: new Vector3(0.25f, 0.5f, 0.75f), BaseColor: new Vector3(0.5f, 0.25f, 1f)),
            new AlphaCase("rgb_texture_control", ModelAlphaMode.Opaque, 255, 255, ColoredTexture: true),
            new AlphaCase("rgb_texture_modulated", ModelAlphaMode.Opaque, 255, 255, ColoredTexture: true,
                VertexColor: new Vector3(0.5f, 0.75f, 1f), BaseColor: new Vector3(0.5f, 1f, 0.25f)),
            new AlphaCase("rgb_untextured_modulated", ModelAlphaMode.Opaque, null, 0,
                VertexColor: new Vector3(0.25f, 0.5f, 0.75f), BaseColor: new Vector3(0.5f, 0.25f, 1f)),
            new AlphaCase("mask_base_factor_below", ModelAlphaMode.Mask, 255, 255, 0.25f),
            new AlphaCase("mask_base_factor_equal", ModelAlphaMode.Mask, 255, 255, 0.5f),
            // BLEND must retain fractional alpha after the extra supported GEQUAL
            // test; replacing its factor with binary coverage would make the last
            // two cards opaque. This is a float projection, not GE byte rounding.
            new AlphaCase("blend_test_below_128", ModelAlphaMode.Blend, 127, 255,
                BlendTestEnabled: true, NativeTestOverride: 0xFF8007, BlendTestCutoff: 128 / 255f),
            new AlphaCase("blend_test_equal_128", ModelAlphaMode.Blend, 128, 255,
                BlendTestEnabled: true, NativeTestOverride: 0xFF8007, BlendTestCutoff: 128 / 255f),
            new AlphaCase("blend_test_above_128", ModelAlphaMode.Blend, 129, 255,
                BlendTestEnabled: true, NativeTestOverride: 0xFF8007, BlendTestCutoff: 128 / 255f),
            new AlphaCase("blend_test_unsupported_compare", ModelAlphaMode.Blend, 64, 255,
                BlendTestEnabled: true, NativeTestOverride: 0xFF8002),
            new AlphaCase("blend_test_unsupported_mask", ModelAlphaMode.Blend, 64, 255,
                BlendTestEnabled: true, NativeTestOverride: 0x7F8007),
            new AlphaCase("blend_test_disabled_reference", ModelAlphaMode.Blend, 64, 255,
                NativeTestOverride: 0xFF8007)
        ];
    }

    private static void AssertWiring(JsonElement row, AlphaCase item)
    {
        var types = row.GetProperty("nodeTypes");
        Assert.Equal("ShaderNodeEmission", types.GetProperty("PSP_EMISSION").GetString());
        Assert.DoesNotContain(types.EnumerateObject()
, node => node.Value.GetString() is "ShaderNodeRGBToBW" or "ShaderNodeBsdfPrincipled");
        AssertLink(row, "PSP_VERTEX_COLOR", "Color", "PSP_BASE_COLOR", 1);
        if (item.TextureAlpha != null)
        {
            AssertLink(row, "PSP_TEXTURE", "Color", "PSP_MODULATE_COLOR", 2);
            AssertLink(row, "PSP_BASE_COLOR", "Color", "PSP_MODULATE_COLOR", 1);
        }

        AssertLink(row, item.TextureAlpha != null ? "PSP_MODULATE_COLOR" : "PSP_BASE_COLOR", "Color", "PSP_EMISSION",
            0);
        if (item.Mode == ModelAlphaMode.Opaque)
        {
            Assert.Equal("DITHERED", row.GetProperty("surfaceMethod").GetString());
            AssertLink(row, "PSP_EMISSION", "Emission", "PSP_OUTPUT", 0);
            Assert.False(types.TryGetProperty("PSP_SURFACE", out _));
            Assert.False(types.TryGetProperty("PSP_TRANSPARENT", out _));
            return;
        }

        AssertLink(row, "PSP_VERTEX_COLOR", "Alpha", "PSP_BASE_ALPHA", 0);
        Assert.Equal(item.BaseAlpha, row.GetProperty("baseAlphaFactor").GetSingle());
        var factor = "PSP_BASE_ALPHA";
        if (item.TextureAlpha != null)
        {
            AssertLink(row, "PSP_BASE_ALPHA", "Value", "PSP_TEXTURE_ALPHA", 0);
            AssertLink(row, "PSP_TEXTURE", "Alpha", "PSP_TEXTURE_ALPHA", 1);
            factor = "PSP_TEXTURE_ALPHA";
        }

        if (item.Mode == ModelAlphaMode.Mask || item.BlendTestCutoff != null)
        {
            Assert.Equal("LESS_THAN", row.GetProperty("operations").GetProperty("PSP_ALPHA_TEST").GetString());
            Assert.Equal("SUBTRACT", row.GetProperty("operations").GetProperty("PSP_COVERAGE").GetString());
            Assert.Equal(item.BlendTestCutoff ?? item.Cutoff, row.GetProperty("cutoff").GetSingle());
            AssertLink(row, factor, "Value", "PSP_ALPHA_TEST", 0);
            AssertLink(row, "PSP_ALPHA_TEST", "Value", "PSP_COVERAGE", 1);
            if (item.BlendTestCutoff != null)
            {
                Assert.Equal("gequal_float_before_blend", row.GetProperty("alphaTestProjection").GetString());
                Assert.Equal("MULTIPLY", row.GetProperty("operations").GetProperty("PSP_BLEND_TEST_ALPHA").GetString());
                AssertLink(row, factor, "Value", "PSP_BLEND_TEST_ALPHA", 0);
                AssertLink(row, "PSP_COVERAGE", "Value", "PSP_BLEND_TEST_ALPHA", 1);
                factor = "PSP_BLEND_TEST_ALPHA";
            }
            else
            {
                factor = "PSP_COVERAGE";
            }
        }
        else
        {
            Assert.False(types.TryGetProperty("PSP_ALPHA_TEST", out _));
            Assert.False(types.TryGetProperty("PSP_BLEND_TEST_ALPHA", out _));
            Assert.NotEqual("gequal_float_before_blend", row.GetProperty("alphaTestProjection").GetString());
        }

        Assert.Equal(item.Mode == ModelAlphaMode.Blend ? "BLENDED" : "DITHERED",
            row.GetProperty("surfaceMethod").GetString());
        AssertLink(row, factor, "Value", "PSP_SURFACE", 0);
        AssertLink(row, "PSP_TRANSPARENT", "BSDF", "PSP_SURFACE", 1);
        AssertLink(row, "PSP_EMISSION", "Emission", "PSP_SURFACE", 2);
        AssertLink(row, "PSP_SURFACE", "Shader", "PSP_OUTPUT", 0);
    }

    private static void AssertLink(JsonElement row, string from, string socket, string to, int input)
    {
        Assert.Contains(row.GetProperty("links").EnumerateArray(), link => link[0].GetString() == from
                                                                           && link[1].GetString() == socket &&
                                                                           link[2].GetString() == to &&
                                                                           link[3].GetInt32() == input);
    }

    private static Vector3 Vector(JsonElement pixel)
    {
        return new Vector3(pixel[0].GetSingle(), pixel[1].GetSingle(), pixel[2].GetSingle());
    }

    private static void AssertPixel(JsonElement actual, Vector3 expected, string label)
    {
        var error = Vector3.Abs(Vector(actual) - expected);
        Assert.True(Math.Max(error.X, Math.Max(error.Y, error.Z)) < 0.02f,
            $"{label}: expected linear RGB {expected}, rendered {Vector(actual)} (tolerance 0.02).");
        Assert.InRange(actual[3].GetSingle(), 0.999f, 1.001f);
    }

    private static ModelDocument CreateDocument(ModelSourceKind kind, AlphaCase[] cases)
    {
        var document = new ModelDocument { Name = "psp-alpha-" + kind, SourceKind = kind };
        document.Scenes.Add(new ModelScene { Name = document.Name });
        for (var index = 0; index < cases.Length; index++)
        {
            var item = cases[index];
            var material = new RenderMaterial
            {
                Name = item.Name,
                AlphaMode = item.Mode,
                AlphaCutoff = item.Cutoff,
                BaseColor = new Vector4(item.BaseRgb, item.BaseAlpha),
                DoubleSided = index % 2 != 0
            };
            if (item.TextureAlpha is { } alpha)
            {
                material.TextureIndex = document.Textures.Count;
                document.Textures.Add(new ModelTexture
                { Name = item.Name + "_texture", PngBytes = Png(alpha, item.ColoredTexture) });
            }

            var state = new PspGeMaterialInfo(index % 2 == 0 ? 1u : 0u,
                item.TextureAlpha != null ? 1u : 0u, item.Mode == ModelAlphaMode.Blend ? 1u : 0u,
                item.AlphaTestEnabled ? 1u : 0u, 0x100, 0x101, 0,
                item.NativeAlphaTest, 0x32, null, null,
                0, CullMode: 0, TextureMode: 0, LightingEnable: 0);
            material.NativeMetadata.Add(new PspGeMaterialRenderMetadata(0x5000u + (uint)index, null, state)
            {
                BaseTextureDecoded = item.TextureAlpha != null,
                BaseTextureBound = item.TextureAlpha != null
            });
            document.Materials.Add(material);
            var x = index % 6 + 0.5f;
            var row = index / 6;
            var y = row + 0.5f;
            var color = new Vector4(item.VertexRgb, item.VertexAlpha / 255f);
            var mesh = new ModelMesh { Name = item.Name };
            mesh.Primitives.Add(new ModelPrimitive
            {
                Name = item.Name,
                MaterialIndex = index,
                Vertices =
                [
                    new ModelVertex(new Vector3(x - 0.42f, y - 0.42f, 0), Vector3.UnitZ, color, Vector2.Zero),
                    new ModelVertex(new Vector3(x + 0.42f, y - 0.42f, 0), Vector3.UnitZ, color, Vector2.UnitX),
                    new ModelVertex(new Vector3(x + 0.42f, y + 0.42f, 0), Vector3.UnitZ, color, Vector2.One),
                    new ModelVertex(new Vector3(x - 0.42f, y + 0.42f, 0), Vector3.UnitZ, color, Vector2.UnitY)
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

    private static byte[] Png(byte alpha, bool colored)
    {
        using var image = new Image<Rgba32>(2, 2,
            colored ? new Rgba32(160, 96, 32, alpha) : new Rgba32(255, 255, 255, alpha));
        using var stream = new MemoryStream();
        image.SaveAsPng(stream);
        return stream.ToArray();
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
        Assert.True(File.Exists(report), "Blender did not produce its alpha report.\n" + log);
    }

    private sealed record AlphaCase(
        string Name,
        ModelAlphaMode Mode,
        byte? TextureAlpha,
        byte VertexAlpha,
        float BaseAlpha = 1f,
        float Cutoff = 0.5f,
        bool ColoredTexture = false,
        Vector3? VertexColor = null,
        Vector3? BaseColor = null,
        bool BlendTestEnabled = false,
        uint? NativeTestOverride = null,
        float? BlendTestCutoff = null)
    {
        internal Vector3 VertexRgb => VertexColor ?? Vector3.One;
        internal Vector3 BaseRgb => BaseColor ?? Vector3.One;
        internal bool AlphaTestEnabled => Mode == ModelAlphaMode.Mask || BlendTestEnabled;
        internal uint NativeAlphaTest => NativeTestOverride ?? 0xFF0007u | ((uint)MathF.Round(Cutoff * 255) << 8);
    }
}