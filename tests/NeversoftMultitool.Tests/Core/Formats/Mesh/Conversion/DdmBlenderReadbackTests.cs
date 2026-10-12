using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Tests.Core.Formats.Video;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Reopens saved static-DDM Blender files with the maintained Shared readback harness.</summary>
/// <param name="paths">The existing external-fixture locator; no game data is copied into source control.</param>
public sealed class DdmBlenderReadbackTests(TestPaths paths)
{
    private const double PositionTolerance = 0.0001;
    private const double ColorTolerance = 1.0 / 65535;
    private const double NormalToleranceDegrees = 0.1;

    /// <summary>Extracts bounded actual packed payloads and five decoded samples inside the existing readback process.</summary>
    private const string PixelReadback = """
        import bpy, hashlib, json, math, pathlib, sys
        args = sys.argv[sys.argv.index('--') + 1:]
        output = args[args.index('--out') + 1] + '.pixels.json'
        images = [image for image in bpy.data.images if image.packed_file is not None]
        assert len(images) <= 128, 'Packed image count exceeds the single-fixture limit'
        result = []
        count = 0
        packed_bytes = 0
        for ordinal, image in enumerate(sorted(images, key=lambda value: value.name)):
            assert image.packed_file.size <= 16 * 1024 * 1024, 'Packed payload exceeds the single-image limit'
            packed_bytes += image.packed_file.size
            assert packed_bytes <= 32 * 1024 * 1024, 'Packed payloads exceed the single-fixture limit'
            payload = bytes(image.packed_file.data)
            payload_path = str(pathlib.Path(output).with_name(pathlib.Path(output).name + '.packed_%04d.png' % ordinal))
            with open(payload_path, 'xb') as stream:
                stream.write(payload)
            width, height = image.size
            assert width > 0 and height > 0, 'Packed image has no decoded pixels'
            coordinates = sorted({(0, 0), (width - 1, 0), (0, height - 1), (width - 1, height - 1), (width // 2, height // 2)})
            samples = []
            for x, y in coordinates:
                offset = (y * width + x) * 4
                rgba = list(image.pixels[offset:offset + 4])
                assert len(rgba) == 4 and all(math.isfinite(value) for value in rgba), 'Invalid decoded pixel'
                count += len(rgba)
                assert count <= 2560, 'Pixel sample budget exceeded'
                samples.append({'x': x, 'y': y, 'rgba': rgba})
            result.append({'name': image.name, 'source_index': image.get('mt_image_index'), 'size': [width, height],
                           'packed_path': payload_path, 'packed_sha256': hashlib.sha256(payload).hexdigest(), 'samples': samples})
        pathlib.Path(output).write_text(json.dumps(result, separators=(',', ':'), allow_nan=False), encoding='utf-8')
        """;

    /// <summary>Verifies stored normals, UVs, colors, material binding and basis from an independently authored triangle.</summary>
    [Fact]
    public async Task ConfiguredBlenderReopensSourceCompleteStaticTriangle()
    {
        var helper = ConfiguredHelper();
        var script = ReadbackScript();
        var directory = new VideoConversionTestDirectory();
        await using var lifetime = new MediaInputOwner(new ExploreArchiveOwner(directory));
        var document = SharedDdmBlendExporterTests.CreateDocument();
        var before = document.Meshes[0].Primitives[0].Vertices.ToArray();
        var output = Export(document, directory.Path, helper, lifetime, TestContext.Current.CancellationToken);
        var readback = await ReadAsync(helper, script, output, directory.Path, "synthetic", lifetime, TestContext.Current.CancellationToken);
        using var data = readback.Data;
        using var pixels = readback.Pixels;

        AssertStoredSource(document, data.RootElement, pixels.RootElement);
        Assert.Equal(before, document.Meshes[0].Primitives[0].Vertices);
    }

    /// <summary>Qualifies ordinary boombox geometry against the same prepared legacy input while preserving the distinct placed reference.</summary>
    [Fact]
    public async Task ConfiguredBlenderReopensBoomboxAndRetainedLegacyGeometry()
    {
        var helper = ConfiguredHelper();
        var script = ReadbackScript();
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Sample/Builds is unavailable; boombox saved-file parity remains unverified.");
        var source = Path.Combine(paths.SampleBuildsDir, "Tony Hawk's Pro Skater 2X (2001-11-3, Xbox - Final)", "frontend", "bboombox.DDM");
        Assert.SkipWhen(!File.Exists(source), "The exact THPS2X bboombox.DDM fixture is unavailable.");
        var reference = Environment.GetEnvironmentVariable("NEVERSOFT_BLENDER_LEGACY_REFERENCE");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(reference) || !File.Exists(reference),
            "Set NEVERSOFT_BLENDER_LEGACY_REFERENCE to the retained bboombox.blend; no baseline is regenerated.");
        var baseline = Path.GetFullPath(reference);
        var token = TestContext.Current.CancellationToken;
        var sourceHash = await HashAsync(source, token);
        Assert.Equal("cc7d4bd98dda52cb6f5788148597bc40ee1d2e8339036c70531e137725563e02", Convert.ToHexStringLower(sourceHash));
        var baselineHash = await HashAsync(baseline, token);
        Assert.Equal("73476977a63265b1b514a2fb0340d2270f03a77f68728285fee401238e881b0e", Convert.ToHexStringLower(baselineHash));
        // The retained CLI reference auto-detected this PSX layout; its placed profile is separate from ordinary geometry.
        Assert.True(File.Exists(Path.ChangeExtension(source, ".psx")), "The retained CLI reference's placed-source companion is absent.");
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(source), FileName = Path.GetFileName(source), OutputStem = "bboombox",
            SourceKind = ModelSourceKind.Ddm, CancellationToken = token
        });
        var originalVertices = document.Meshes.SelectMany(static mesh => mesh.Primitives)
            .SelectMany(static primitive => primitive.Vertices).ToArray();
        var directory = new VideoConversionTestDirectory();
        await using var lifetime = new MediaInputOwner(new ExploreArchiveOwner(directory));
        var output = Export(document, directory.Path, helper, lifetime, token);
        var legacyOutput = ExportLegacy(document, directory.Path, helper, lifetime, token);
        var candidate = await ReadAsync(helper, script, output, directory.Path, "candidate", lifetime, token);
        using var candidateData = candidate.Data;
        using var candidatePixels = candidate.Pixels;
        var legacy = await ReadAsync(helper, script, legacyOutput, directory.Path, "legacy", lifetime, token);
        using var legacyData = legacy.Data;
        using var legacyPixels = legacy.Pixels;

        AssertStoredSource(document, candidateData.RootElement, candidatePixels.RootElement);
        AssertLegacyGeometry(legacyData.RootElement, candidateData.RootElement);
        AssertSavedPixels(document, legacyData.RootElement, legacyPixels.RootElement, candidateData.RootElement, candidatePixels.RootElement);
        Assert.Equal(originalVertices, document.Meshes.SelectMany(static mesh => mesh.Primitives)
            .SelectMany(static primitive => primitive.Vertices).ToArray());
        Assert.Equal(sourceHash, await HashAsync(source, token));
        Assert.Equal(baselineHash, await HashAsync(baseline, token));
    }

    /// <summary>Exercises the default application writer; reopened Shared source identities and geometry exclude a fallback qualification.</summary>
    /// <param name="document">The unchanged prepared ordinary DDM.</param>
    /// <param name="directory">The test-owned output directory.</param>
    /// <param name="helper">The explicitly configured Blender executable.</param>
    /// <param name="lifetime">The shared owner retaining test paths until every process has retired.</param>
    /// <param name="cancellationToken">The owning test's cancellation token.</param>
    /// <returns>The one confirmed Shared Blender output path.</returns>
    private static string Export(ModelDocument document, string directory, string helper, MediaInputOwner lifetime,
        CancellationToken cancellationToken) => ExportOwned(document,
        () => new BlendModelExporter().Export(document, new MeshExportRequest
        {
            OutputDirectory = directory, OutputStem = "shared-ddm", Format = MeshOutputFormat.Blend,
            BlenderHelperPath = helper, CancellationToken = cancellationToken
        }), lifetime);

    /// <summary>Uses the unchanged production legacy helper on the exact same prepared ordinary document.</summary>
    /// <param name="document">The same borrowed source supplied to the default application writer.</param>
    /// <param name="directory">The test-owned output directory, without altering the retained placed reference.</param>
    /// <param name="helper">The explicitly configured Blender executable.</param>
    /// <param name="lifetime">The shared owner retaining test paths through process retirement.</param>
    /// <param name="cancellationToken">The original processing token.</param>
    /// <returns>The confirmed ordinary legacy output under its distinct test-owned filename.</returns>
    private static string ExportLegacy(ModelDocument document, string directory, string helper, MediaInputOwner lifetime,
        CancellationToken cancellationToken) => ExportOwned(document,
        () => new BlendModelExporter(BlendModelExporter.RunHelper).Export(document, new MeshExportRequest
        {
            OutputDirectory = directory, OutputStem = "ordinary-legacy", Format = MeshOutputFormat.Blend,
            BlenderHelperPath = helper, CancellationToken = cancellationToken
        }), lifetime);

    /// <summary>Retains test paths after the existing marked process owner and preserves the original writer failure.</summary>
    /// <param name="document">The borrowed prepared source used for unchanged output accounting.</param>
    /// <param name="write">The actual application or unchanged legacy exporter callback.</param>
    /// <param name="lifetime">The existing shared test-path owner, never another processing owner.</param>
    /// <returns>The one confirmed output path after actual writer publication.</returns>
    private static string ExportOwned(ModelDocument document, Func<MeshExportResult> write, MediaInputOwner lifetime)
    {
        var lease = lifetime.AcquireLease();
        var retained = false;
        try
        {
            var result = write();
            Assert.Equal(document.TriangleCount, result.Triangles);
            var output = Assert.Single(result.OutputPaths);
            Assert.True(new FileInfo(output).Length > 0);
            return output;
        }
        catch (Exception failure)
        {
            if (failure.Data[StreamingMediaProcess.RetirementDataKey] is IAsyncDisposable process)
            {
                var owner = new MediaInputOwner(process, lease);
                failure.Data[StreamingMediaProcess.RetirementDataKey] = owner;
                retained = true;
                try
                {
                    owner.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
                catch (Exception cleanup)
                {
                    failure.Data["DdmBlenderReadback.CleanupFailure"] = cleanup;
                }
            }
            throw;
        }
        finally
        {
            if (!retained)
            {
                lease.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }
    }

    /// <summary>Uses a separate bounded native process to inspect the saved file rather than its package manifest.</summary>
    /// <param name="helper">The explicitly configured Blender executable.</param>
    /// <param name="script">The existing maintained Shared readback script.</param>
    /// <param name="blend">The saved output or immutable retained baseline.</param>
    /// <param name="directory">The test-owned small receipt directory.</param>
    /// <param name="stem">The receipt's distinct filename.</param>
    /// <param name="lifetime">The shared owner retaining test paths until native process retirement.</param>
    /// <param name="cancellationToken">The owning test's cancellation token.</param>
    /// <returns>The reopened file's actual stored data and bounded decoded samples.</returns>
    private static async Task<(JsonDocument Data, JsonDocument Pixels)> ReadAsync(string helper, string script, string blend, string directory,
        string stem, MediaInputOwner lifetime, CancellationToken cancellationToken)
    {
        var receipt = Path.Combine(directory, stem + ".json");
        var start = new ProcessStartInfo(helper)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in new[] { "--background", "--factory-startup", blend, "--python-exit-code", "1",
                     "--python-expr", PixelReadback, "--python", script, "--", "--out", receipt, "--include-values" })
        {
            start.ArgumentList.Add(argument);
        }
        var lease = lifetime.AcquireLease();
        MediaProcessResult result;
        try
        {
            result = await MediaProcessRunner.RunOwnedDiagnosticsAsync(start, inputOwner: lease,
                completionGrace: TimeSpan.FromSeconds(5), diagnosticName: "DDM saved-file readback",
                executionLimits: new MediaProcessExecutionLimits(TimeSpan.FromMinutes(2)), cancellationToken: cancellationToken);
        }
        catch (Exception failure)
        {
            if (failure.Data[StreamingMediaProcess.RetirementDataKey] is IAsyncDisposable retained)
            {
                try
                {
                    await retained.DisposeAsync();
                }
                catch (Exception cleanup)
                {
                    failure.Data["DdmBlenderReadback.CleanupFailure"] = cleanup;
                }
            }
            else
            {
                await lease.DisposeAsync();
            }
            throw;
        }
        Assert.True(result.ExitCode == 0, result.StandardError + Environment.NewLine + result.StandardOutputText);
        Assert.True(new FileInfo(receipt).Length is > 0 and <= 32 * 1024 * 1024, "Readback exceeds the single-fixture receipt budget.");
        await using var input = File.OpenRead(receipt);
        var json = await JsonDocument.ParseAsync(input, cancellationToken: cancellationToken);
        try
        {
            Assert.Equal("multitool.blender-readback/1", json.RootElement.GetProperty("schema").GetString());
            var pixelReceipt = receipt + ".pixels.json";
            Assert.True(new FileInfo(pixelReceipt).Length is > 0 and <= 1024 * 1024);
            await using var sampled = File.OpenRead(pixelReceipt);
            var pixels = await JsonDocument.ParseAsync(sampled, cancellationToken: cancellationToken);
            try
            {
                foreach (var payload in pixels.RootElement.EnumerateArray())
                {
                    var path = Path.GetFullPath(payload.GetProperty("packed_path").GetString()!);
                    Assert.Equal(Path.GetFullPath(directory), Path.GetDirectoryName(path));
                    Assert.StartsWith(stem + ".json.pixels.json.packed_", Path.GetFileName(path), StringComparison.Ordinal);
                    Assert.Equal(payload.GetProperty("packed_sha256").GetString(), Convert.ToHexStringLower(await HashAsync(path, cancellationToken)));
                }
                return (json, pixels);
            }
            catch
            {
                pixels.Dispose();
                throw;
            }
        }
        catch
        {
            json.Dispose();
            throw;
        }
    }

    /// <summary>Checks actual source corner semantics and packed originals, independent of the retained legacy export.</summary>
    /// <param name="source">The prepared source still owned by the test.</param>
    /// <param name="dump">The reopened candidate's stored Blender data.</param>
    /// <param name="pixels">Actual bounded decoded pixel samples from the same background process.</param>
    private static void AssertStoredSource(ModelDocument source, JsonElement dump, JsonElement pixels)
    {
        var expected = SourceCorners(source);
        var actual = StoredCorners(dump);
        AssertCorners(expected, actual, compareNormals: true);
        Assert.Empty(dump.GetProperty("armatures").EnumerateArray());
        Assert.Empty(dump.GetProperty("actions").EnumerateArray());
        AssertHierarchy(source, dump);
        foreach (var mesh in dump.GetProperty("meshes").EnumerateArray())
        {
            Assert.True(mesh.GetProperty("custom_normals").GetProperty("has_custom_normals").GetBoolean());
            Assert.All(mesh.GetProperty("polygon_loop_totals").GetProperty("values").EnumerateArray(),
                static value => Assert.Equal(3, value.GetInt32()));
        }
        Assert.All(source.Materials, static material => Assert.Equal(ModelAlphaMode.Opaque, material.AlphaMode));
        var images = SourceImages(dump);
        Assert.Equal(source.Textures.Count, images.Length);
        for (var index = 0; index < source.Textures.Count; index++)
        {
            var texture = source.Textures[index];
            var sourceIndex = index;
            var hash = Convert.ToHexStringLower(SHA256.HashData(texture.PngBytes!));
            var image = Assert.Single(images, item => item.GetProperty("properties").GetProperty("mt_image_index").GetInt32() == sourceIndex);
            Assert.Equal(hash, image.GetProperty("packed_sha256").GetString());
            Assert.True(image.GetProperty("is_packed").GetBoolean());
            Assert.True(image.GetProperty("fake_user").GetBoolean());
            Assert.Equal("sRGB", image.GetProperty("colorspace").GetString());
            // Opaque samples retain independent RGBA channels; this mode does not alter packed source bytes.
            Assert.Equal("CHANNEL_PACKED", image.GetProperty("alpha_mode").GetString());
            using var decoded = Image.Load<Rgba32>(texture.PngBytes!);
            var sampled = Assert.Single(pixels.EnumerateArray(), item => item.GetProperty("source_index").ValueKind == JsonValueKind.Number &&
                item.GetProperty("source_index").GetInt32() == sourceIndex);
            Assert.Equal(image.GetProperty("packed_sha256").GetString(), sampled.GetProperty("packed_sha256").GetString());
            Assert.Equal(decoded.Width, sampled.GetProperty("size")[0].GetInt32());
            Assert.Equal(decoded.Height, sampled.GetProperty("size")[1].GetInt32());
            using var saved = LoadPackedImage(sampled);
            Assert.Equal(decoded.Width, saved.Width);
            Assert.Equal(decoded.Height, saved.Height);
            Assert.Equal(DecodedRgbaHash(decoded), DecodedRgbaHash(saved));
            foreach (var sample in sampled.GetProperty("samples").EnumerateArray())
            {
                var x = sample.GetProperty("x").GetInt32();
                var y = decoded.Height - 1 - sample.GetProperty("y").GetInt32();
                Assert.InRange(Math.Abs(decoded[x, y].A / 255.0 - sample.GetProperty("rgba")[3].GetDouble()), 0, 0.000001);
            }
        }
        AssertMaterials(source, dump);
    }

    /// <summary>Checks actual source-indexed material values and connected vertex-color/texture multiplication.</summary>
    /// <param name="source">The admitted opaque, unlit material interpretation.</param>
    /// <param name="dump">The reopened material graphs and their links.</param>
    private static void AssertMaterials(ModelDocument source, JsonElement dump)
    {
        var materials = dump.GetProperty("materials").EnumerateArray()
            .Where(static value => value.GetProperty("properties").TryGetProperty("mt_material_index", out _)).ToArray();
        var images = SourceImages(dump);
        for (var index = 0; index < source.Materials.Count; index++)
        {
            var materialIndex = index;
            var variants = materials.Where(value => value.GetProperty("properties").GetProperty("mt_material_index").GetInt32() == materialIndex).ToArray();
            Assert.NotEmpty(variants);
            foreach (var material in variants)
            {
                var original = source.Materials[index];
                Assert.True(material.GetProperty("use_nodes").GetBoolean());
                Assert.Equal(!original.DoubleSided, material.GetProperty("use_backface_culling").GetBoolean());
                var diffuse = material.GetProperty("diffuse_color").EnumerateArray().Select(static value => value.GetSingle()).ToArray();
                Assert.InRange(Vector4.Distance(original.BaseColor, new Vector4(diffuse[0], diffuse[1], diffuse[2], diffuse[3])), 0, 0.000001f);
                var tree = material.GetProperty("node_tree");
                var vertex = Assert.Single(tree.GetProperty("nodes").EnumerateArray(),
                    static node => node.GetProperty("type").GetString() == "ShaderNodeVertexColor");
                // The importer folds the exact neutral RGB multiplier; this compares that vector identity,
                // not approximate numerical fidelity or the independent opaque alpha channel.
                var requiresMultiplication = original.TextureIndex is not null ||
                    !new Vector3(original.BaseColor.X, original.BaseColor.Y, original.BaseColor.Z).Equals(Vector3.One);
                Assert.True(ReachesOutput(tree, vertex.GetProperty("name").GetString()!, requiresMultiplication),
                    "Saved vertex colors are not connected to the material output with the required modulation.");
                if (original.TextureIndex is { } textureIndex)
                {
                    var image = Assert.Single(images, value => value.GetProperty("properties").GetProperty("mt_image_index").GetInt32() == textureIndex);
                    Assert.Contains(tree.GetProperty("nodes").EnumerateArray(), node =>
                        node.GetProperty("type").GetString() == "ShaderNodeTexImage" &&
                        node.GetProperty("image").GetString() == image.GetProperty("name").GetString() &&
                        ReachesOutput(tree, node.GetProperty("name").GetString()!, requiresMultiplication: true));
                }
            }
        }
    }

    /// <summary>Follows saved valid links and checks the required modulation before the actual material output.</summary>
    /// <param name="tree">The actual readback node tree.</param>
    /// <param name="start">The vertex-color or sampled-texture node.</param>
    /// <param name="requiresMultiplication">Whether texture or nonwhite base color requires a modulation node.</param>
    /// <returns>True only for a connected path with the required modulation; multiplying by constant one may be eliminated.</returns>
    private static bool ReachesOutput(JsonElement tree, string start, bool requiresMultiplication)
    {
        var nodes = tree.GetProperty("nodes").EnumerateArray().ToDictionary(
            static node => node.GetProperty("name").GetString()!, StringComparer.Ordinal);
        var links = tree.GetProperty("links").EnumerateArray().Where(static link => link.GetProperty("is_valid").GetBoolean())
            .ToLookup(static link => link.GetProperty("from_node").GetString()!, static link => link.GetProperty("to_node").GetString()!, StringComparer.Ordinal);
        var visited = new HashSet<(string Name, bool Multiplied)>();
        var pending = new Queue<(string Name, bool Multiplied)>();
        pending.Enqueue((start, false));
        while (pending.TryDequeue(out var item))
        {
            if (!visited.Add(item))
            {
                continue;
            }
            var node = nodes[item.Name];
            var multiplied = item.Multiplied || node.TryGetProperty("operation", out var operation) && operation.GetString() == "MULTIPLY";
            if ((!requiresMultiplication || multiplied) && node.GetProperty("type").GetString() == "ShaderNodeOutputMaterial")
            {
                return true;
            }
            foreach (var target in links[item.Name])
            {
                pending.Enqueue((target, multiplied));
            }
        }
        return false;
    }

    /// <summary>Checks same-profile legacy placement and triangle corners while allowing writer-specific object names.</summary>
    /// <param name="legacy">The immutable earlier saved export.</param>
    /// <param name="candidate">The independently reopened Shared candidate.</param>
    private static void AssertLegacyGeometry(JsonElement legacy, JsonElement candidate)
    {
        AssertCorners(StoredCorners(legacy), StoredCorners(candidate), compareNormals: false);
    }

    /// <summary>Compares complete saved RGBA content and actual Blender samples through explicit unique fixture bindings.</summary>
    /// <param name="source">The same prepared source, retaining original image ordinals, names and material bindings.</param>
    /// <param name="legacyData">The retained file's packed-image identities.</param>
    /// <param name="legacyPixels">The retained file's independently decoded pixel samples.</param>
    /// <param name="candidateData">The candidate's packed-image identities.</param>
    /// <param name="candidatePixels">The candidate's independently decoded pixel samples.</param>
    private static void AssertSavedPixels(ModelDocument source, JsonElement legacyData, JsonElement legacyPixels,
        JsonElement candidateData, JsonElement candidatePixels)
    {
        var legacyImages = PackedImages(legacyData);
        var candidateImages = SourceImages(candidateData);
        Assert.Equal(source.Textures.Count, legacyImages.Length);
        Assert.Equal(source.Textures.Count, source.Textures.Select(static texture => texture.Name).Distinct(StringComparer.Ordinal).Count());
        for (var index = 0; index < source.Textures.Count; index++)
        {
            var sourceIndex = index;
            var image = Assert.Single(candidateImages, value => value.GetProperty("properties").GetProperty("mt_image_index").GetInt32() == sourceIndex);
            var previous = Assert.Single(legacyImages, value => value.GetProperty("name").GetString() == source.Textures[sourceIndex].Name);
            var expected = Assert.Single(legacyPixels.EnumerateArray(), value => value.GetProperty("name").GetString() == previous.GetProperty("name").GetString());
            var actual = Assert.Single(candidatePixels.EnumerateArray(), value => value.GetProperty("source_index").ValueKind == JsonValueKind.Number &&
                value.GetProperty("source_index").GetInt32() == sourceIndex);
            Assert.Equal(previous.GetProperty("packed_sha256").GetString(), expected.GetProperty("packed_sha256").GetString());
            Assert.Equal(image.GetProperty("packed_sha256").GetString(), actual.GetProperty("packed_sha256").GetString());
            using var legacyImage = LoadPackedImage(expected);
            using var currentImage = LoadPackedImage(actual);
            Assert.Equal(currentImage.Width, legacyImage.Width);
            Assert.Equal(currentImage.Height, legacyImage.Height);
            var diagnostic = DescribePixelMismatch(currentImage, legacyImage, sourceIndex, source.Textures[sourceIndex].Name,
                actual.GetProperty("packed_path").GetString()!, expected.GetProperty("packed_path").GetString()!);
            TestContext.Current.TestOutputHelper?.WriteLine(diagnostic);
            AssertLegacyOpaqueTextureRule(source, sourceIndex, currentImage, legacyImage, diagnostic);
            Assert.Equal(expected.GetProperty("size").GetRawText(), actual.GetProperty("size").GetRawText());
            AssertBlenderSamples(expected, actual, legacyImage);
            foreach (var material in source.Materials.Where(material => material.TextureIndex == sourceIndex))
            {
                var bound = Assert.Single(legacyData.GetProperty("materials").EnumerateArray(),
                    value => value.GetProperty("name").GetString() == material.Name);
                Assert.Contains(bound.GetProperty("node_tree").GetProperty("nodes").EnumerateArray(), node =>
                    node.GetProperty("type").GetString() == "ShaderNodeTexImage" &&
                    node.GetProperty("image").GetString() == previous.GetProperty("name").GetString());
            }
        }
    }

    /// <summary>Accounts for the legacy blanket luminance-alpha heuristic only in the verified opaque ordinary-DDM profile.</summary>
    /// <param name="source">The original ordinary DDM retaining source material interpretation.</param>
    /// <param name="sourceIndex">The exact original texture ordinal.</param>
    /// <param name="current">The current saved payload already verified byte-RGBA exact against the source.</param>
    /// <param name="legacy">The same-profile legacy saved payload.</param>
    /// <param name="diagnostic">Complete observed channel counts and error evidence retained on assertion failure.</param>
    private static void AssertLegacyOpaqueTextureRule(ModelDocument source, int sourceIndex, Image<Rgba32> current,
        Image<Rgba32> legacy, string diagnostic)
    {
        Assert.Equal(ModelSourceKind.Ddm, source.SourceKind);
        var bindings = source.Materials.Where(material => material.TextureIndex == sourceIndex).ToArray();
        Assert.NotEmpty(bindings);
        Assert.All(bindings, static material =>
        {
            Assert.True(material.Unlit);
            Assert.Equal(ModelAlphaMode.Opaque, material.AlphaMode);
            Assert.NotEmpty(material.NativeMetadata);
            Assert.All(material.NativeMetadata, static metadata =>
                Assert.Equal(0u, Assert.IsType<DdmBlendRenderMetadata>(metadata).BlendMode));
        });
        var minimumAlpha = 255;
        var maximumAlpha = 0;
        var minimumLuminance = 1f;
        current.ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                foreach (var pixel in rows.GetRowSpan(y))
                {
                    minimumAlpha = Math.Min(minimumAlpha, pixel.A);
                    maximumAlpha = Math.Max(maximumAlpha, pixel.A);
                    minimumLuminance = Math.Min(minimumLuminance,
                        pixel.R / 255f * 0.299f + pixel.G / 255f * 0.587f + pixel.B / 255f * 0.114f);
                }
            }
        });
        // The admitted opaque source has uniform authored alpha. Legacy metadata incorrectly enables this PS2 heuristic.
        var synthesized = minimumAlpha == maximumAlpha && minimumLuminance <= 0.05f;
        long rgbErrors = 0;
        long unexplainedAlpha = 0;
        current.ProcessPixelRows(legacy, (currentRows, legacyRows) =>
        {
            for (var y = 0; y < currentRows.Height; y++)
            {
                var currentRow = currentRows.GetRowSpan(y);
                var legacyRow = legacyRows.GetRowSpan(y);
                for (var x = 0; x < currentRow.Length; x++)
                {
                    var original = currentRow[x];
                    var prior = legacyRow[x];
                    if (original.R != prior.R || original.G != prior.G || original.B != prior.B) { rgbErrors++; }
                    var predicted = synthesized
                        ? Math.Clamp((int)Math.Round((original.R / 255f * 0.299f + original.G / 255f * 0.587f +
                            original.B / 255f * 0.114f) * 255), 0, 255)
                        : original.A;
                    // Blender saves the generated float alpha as an eight-bit PNG; only this quantization gets one byte.
                    if (Math.Abs(prior.A - predicted) > (synthesized ? 1 : 0)) { unexplainedAlpha++; }
                }
            }
        });
        var rule = synthesized ? "Legacy BT.601 luminance-alpha synthesis; PNG quantization allowance one byte."
            : "Luminance-alpha trigger absent; original alpha must remain byte-exact.";
        TestContext.Current.TestOutputHelper?.WriteLine(rule);
        Assert.True(rgbErrors == 0 && unexplainedAlpha == 0,
            diagnostic + Environment.NewLine + rule + Environment.NewLine + string.Create(CultureInfo.InvariantCulture,
                $"Unexplained RGB pixels={rgbErrors}; unexplained alpha pixels={unexplainedAlpha}."));
    }

    /// <summary>Keeps actual Blender RGB samples exact while validating legacy alpha against its own decoded saved payload.</summary>
    /// <param name="legacy">The legacy sample locations and actual Blender float values.</param>
    /// <param name="current">The corresponding current actual Blender values.</param>
    /// <param name="legacyImage">The independently decoded legacy saved image.</param>
    private static void AssertBlenderSamples(JsonElement legacy, JsonElement current, Image<Rgba32> legacyImage)
    {
        var previous = legacy.GetProperty("samples").EnumerateArray().ToArray();
        var actual = current.GetProperty("samples").EnumerateArray().ToArray();
        Assert.Equal(previous.Length, actual.Length);
        for (var index = 0; index < previous.Length; index++)
        {
            var x = previous[index].GetProperty("x").GetInt32();
            var y = previous[index].GetProperty("y").GetInt32();
            Assert.Equal(x, actual[index].GetProperty("x").GetInt32());
            Assert.Equal(y, actual[index].GetProperty("y").GetInt32());
            for (var channel = 0; channel < 3; channel++)
            {
                Assert.Equal(previous[index].GetProperty("rgba")[channel].GetDouble(),
                    actual[index].GetProperty("rgba")[channel].GetDouble());
            }
            Assert.InRange(Math.Abs(legacyImage[x, legacyImage.Height - 1 - y].A / 255.0 -
                previous[index].GetProperty("rgba")[3].GetDouble()), 0, 0.000001);
        }
    }

    /// <summary>Decodes one actual saved packed payload after bounding its encoded length and decoded dimensions.</summary>
    /// <param name="payload">The test-owned extraction recorded by the existing readback process.</param>
    /// <returns>The caller-owned complete RGBA image; the encoded file is read through a bounded cursor.</returns>
    private static Image<Rgba32> LoadPackedImage(JsonElement payload)
    {
        var path = payload.GetProperty("packed_path").GetString()!;
        Assert.InRange(new FileInfo(path).Length, 1, 16 * 1024 * 1024);
        using var input = File.OpenRead(path);
        var information = Image.Identify(input);
        Assert.InRange(information.Width, 1, 32768);
        Assert.InRange(information.Height, 1, 32768);
        Assert.InRange((long)information.Width * information.Height, 1, 16 * 1024 * 1024);
        input.Position = 0;
        return Image.Load<Rgba32>(input);
    }

    /// <summary>Hashes every top-down Rgba32 pixel row without allocating another complete decoded pixel array.</summary>
    /// <param name="image">The independently decoded original or actual saved payload.</param>
    /// <returns>The complete canonical byte-RGBA content hash, without color or alpha tolerance.</returns>
    private static byte[] DecodedRgbaHash(Image<Rgba32> image)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        image.ProcessPixelRows(rows =>
        {
            for (var row = 0; row < rows.Height; row++)
            {
                hash.AppendData(MemoryMarshal.AsBytes(rows.GetRowSpan(row)));
            }
        });
        return hash.GetHashAndReset();
    }

    /// <summary>Describes complete observed RGBA differences without changing either image or retaining pixel arrays.</summary>
    /// <param name="current">The source-complete current saved texture.</param>
    /// <param name="legacy">The independently decoded same-profile legacy texture.</param>
    /// <param name="sourceIndex">The exact original texture ordinal.</param>
    /// <param name="sourceName">The independently verified unique fixture texture name.</param>
    /// <param name="currentPath">The test-owned current packed payload.</param>
    /// <param name="legacyPath">The test-owned legacy packed payload.</param>
    /// <returns>Per-channel mismatch counts and maximum byte errors, with at most eight top-down pixel examples.</returns>
    private static string DescribePixelMismatch(Image<Rgba32> current, Image<Rgba32> legacy, int sourceIndex,
        string sourceName, string currentPath, string legacyPath)
    {
        var counts = new long[4];
        var maximum = new int[4];
        var difference = new int[4];
        var examples = new List<string>(8);
        long mismatchedPixels = 0;
        current.ProcessPixelRows(legacy, (currentRows, legacyRows) =>
        {
            for (var y = 0; y < currentRows.Height; y++)
            {
                var currentRow = currentRows.GetRowSpan(y);
                var legacyRow = legacyRows.GetRowSpan(y);
                for (var x = 0; x < currentRow.Length; x++)
                {
                    var actual = currentRow[x];
                    var expected = legacyRow[x];
                    difference[0] = Math.Abs(actual.R - expected.R);
                    difference[1] = Math.Abs(actual.G - expected.G);
                    difference[2] = Math.Abs(actual.B - expected.B);
                    difference[3] = Math.Abs(actual.A - expected.A);
                    var differs = false;
                    for (var channel = 0; channel < difference.Length; channel++)
                    {
                        if (difference[channel] == 0) { continue; }
                        differs = true;
                        counts[channel]++;
                        maximum[channel] = Math.Max(maximum[channel], difference[channel]);
                    }
                    if (!differs) { continue; }
                    mismatchedPixels++;
                    if (examples.Count < 8)
                    {
                        examples.Add(string.Create(CultureInfo.InvariantCulture,
                            $"({x},{y}) current RGBA=({actual.R},{actual.G},{actual.B},{actual.A}); legacy RGBA=({expected.R},{expected.G},{expected.B},{expected.A})"));
                    }
                }
            }
        });
        return string.Create(CultureInfo.InvariantCulture, $"""
                   Complete saved RGBA8 comparison: source texture {sourceIndex} '{sourceName}', {current.Width}x{current.Height}.
                   Current payload: {Path.GetFileName(currentPath)}; legacy payload: {Path.GetFileName(legacyPath)}.
                   Differing pixels: {mismatchedPixels}; channel counts R={counts[0]}, G={counts[1]}, B={counts[2]}, A={counts[3]}.
                   Maximum absolute byte error R={maximum[0]}, G={maximum[1]}, B={maximum[2]}, A={maximum[3]}.
                   """) +
               Environment.NewLine + string.Join(Environment.NewLine, examples);
    }

    /// <summary>Selects canonical source-indexed images, excluding Blender built-ins and unrelated datablocks.</summary>
    /// <param name="dump">The reopened Shared saved-file data.</param>
    /// <returns>The exact source image objects, whose preserved identity is independent of their display names.</returns>
    private static JsonElement[] SourceImages(JsonElement dump) => dump.GetProperty("images").EnumerateArray()
        .Where(static image => image.GetProperty("properties").TryGetProperty("mt_image_index", out var index) &&
            index.ValueKind == JsonValueKind.Number).ToArray();

    /// <summary>Selects actual packed image payloads for legacy comparison without assuming source metadata exists.</summary>
    /// <param name="dump">The reopened retained legacy file.</param>
    /// <returns>Only saved packed images; Render Result and other unpacked built-ins do not participate.</returns>
    private static JsonElement[] PackedImages(JsonElement dump) => dump.GetProperty("images").EnumerateArray()
        .Where(static image => image.GetProperty("is_packed").GetBoolean()).ToArray();

    /// <summary>Expands source placement and the explicit legacy positive-X quarter turn into oriented corners.</summary>
    /// <param name="source">The complete static presentation document.</param>
    /// <returns>World positions, world normal directions, Blender UVs and unmodified source colors.</returns>
    private static List<(Vector3 Position, Vector3 Normal, Vector2 Uv, Vector4 Color)> SourceCorners(ModelDocument source)
    {
        var result = new List<(Vector3, Vector3, Vector2, Vector4)>();
        var parents = new Dictionary<int, int>();
        for (var index = 0; index < source.Nodes.Count; index++)
        {
            foreach (var child in source.Nodes[index].ChildNodeIndices)
            {
                parents.Add(child, index);
            }
        }
        for (var index = 0; index < source.Nodes.Count; index++)
        {
            if (source.Nodes[index].MeshIndex is not { } meshIndex)
            {
                continue;
            }
            var world = source.Nodes[index].Transform;
            var parent = index;
            while (parents.TryGetValue(parent, out parent))
            {
                world *= source.Nodes[parent].Transform;
            }
            Assert.True(Matrix4x4.Invert(world, out var inverse));
            var normals = Matrix4x4.Transpose(inverse);
            foreach (var primitive in source.Meshes[meshIndex].Primitives)
            {
                foreach (var vertexIndex in primitive.Indices)
                {
                    var vertex = primitive.Vertices[vertexIndex];
                    var position = Vector3.Transform(vertex.Position, world);
                    var normal = Vector3.Normalize(Vector3.TransformNormal(vertex.Normal, normals));
                    result.Add((new Vector3(position.X, -position.Z, position.Y), new Vector3(normal.X, -normal.Z, normal.Y),
                        new Vector2(vertex.TexCoord.X, 1 - vertex.TexCoord.Y), vertex.Color));
                }
            }
        }
        return result;
    }

    /// <summary>Expands saved mesh loops through actual object matrices, preserving color attribute domains.</summary>
    /// <param name="dump">The saved-file readback with numeric arrays enabled.</param>
    /// <returns>Stored world positions, directions, UVs and raw color semantics for every triangle corner.</returns>
    private static List<(Vector3 Position, Vector3 Normal, Vector2 Uv, Vector4 Color)> StoredCorners(JsonElement dump)
    {
        var result = new List<(Vector3, Vector3, Vector2, Vector4)>();
        var meshes = dump.GetProperty("meshes").EnumerateArray().ToDictionary(
            static mesh => mesh.GetProperty("name").GetString()!, StringComparer.Ordinal);
        foreach (var item in dump.GetProperty("objects").EnumerateArray())
        {
            if (item.GetProperty("type").GetString() != "MESH")
            {
                continue;
            }
            var mesh = meshes[item.GetProperty("data").GetString()!];
            var matrix = item.GetProperty("matrix_world").EnumerateArray()
                .SelectMany(static row => row.EnumerateArray().Select(static number => number.GetSingle())).ToArray();
            var world = new Matrix4x4(matrix[0], matrix[4], matrix[8], matrix[12], matrix[1], matrix[5], matrix[9], matrix[13],
                matrix[2], matrix[6], matrix[10], matrix[14], matrix[3], matrix[7], matrix[11], matrix[15]);
            Assert.True(Matrix4x4.Invert(world, out var inverse));
            var normalMatrix = Matrix4x4.Transpose(inverse);
            var positions = Values(mesh.GetProperty("positions"));
            var corners = mesh.GetProperty("loop_vertex_indices").GetProperty("values").EnumerateArray().Select(static value => value.GetInt32()).ToArray();
            var normals = Values(mesh.GetProperty("custom_normals").GetProperty("corner_normals"));
            var uv = Values(mesh.GetProperty("uv_maps")[0].GetProperty("values"));
            var colorAttribute = Assert.Single(mesh.GetProperty("color_attributes").EnumerateArray(),
                static attribute => attribute.GetProperty("name").GetString() == "Color");
            var colors = Values(colorAttribute.GetProperty("values"));
            var pointColor = colorAttribute.GetProperty("domain").GetString() == "POINT";
            for (var corner = 0; corner < corners.Length; corner++)
            {
                var vertex = corners[corner];
                var color = (pointColor ? vertex : corner) * 4;
                result.Add((Vector3.Transform(new Vector3(positions[vertex * 3], positions[vertex * 3 + 1], positions[vertex * 3 + 2]), world),
                    Vector3.Normalize(Vector3.TransformNormal(new Vector3(normals[corner * 3], normals[corner * 3 + 1], normals[corner * 3 + 2]), normalMatrix)),
                    new Vector2(uv[corner * 2], uv[corner * 2 + 1]), new Vector4(colors[color], colors[color + 1], colors[color + 2], colors[color + 3])));
            }
        }
        return result;
    }

    /// <summary>Compares exact triangle-corner multiplicity with bounded stored float errors, independently of mesh splitting.</summary>
    /// <param name="expected">The source or retained legacy corners.</param>
    /// <param name="actual">The reopened candidate corners.</param>
    /// <param name="compareNormals">Whether source-authored normal direction is part of this comparison.</param>
    private static void AssertCorners(List<(Vector3 Position, Vector3 Normal, Vector2 Uv, Vector4 Color)> expected,
        List<(Vector3 Position, Vector3 Normal, Vector2 Uv, Vector4 Color)> actual, bool compareNormals)
    {
        Assert.Equal(expected.Count, actual.Count);
        Assert.Equal(OrientedTriangles(expected), OrientedTriangles(actual));
        var groups = actual.GroupBy(static corner => CornerKey(corner.Position, corner.Uv))
            .ToDictionary(static group => group.Key, static group => group.ToList(), StringComparer.Ordinal);
        var maximumNormalDistance = 2 * Math.Sin(NormalToleranceDegrees * Math.PI / 360);
        foreach (var corner in expected)
        {
            var key = CornerKey(corner.Position, corner.Uv);
            Assert.True(groups.TryGetValue(key, out var candidates), "Missing saved geometry/UV corner: " + key);
            var match = candidates.FindIndex(value => Vector3.Distance(corner.Position, value.Position) <= PositionTolerance &&
                Vector2.Distance(corner.Uv, value.Uv) <= PositionTolerance && Vector4.Distance(corner.Color, value.Color) <= ColorTolerance * 2 &&
                (!compareNormals || Vector3.Distance(corner.Normal, value.Normal) <= maximumNormalDistance));
            Assert.True(match >= 0, "Saved position, UV or color differs: " + key);
            if (compareNormals)
            {
                var distance = Vector3.Distance(corner.Normal, candidates[match].Normal);
                var angle = 2 * Math.Asin(Math.Clamp(distance / 2, 0, 1)) * 180 / Math.PI;
                Assert.InRange(angle, 0, NormalToleranceDegrees);
            }
            candidates.RemoveAt(match);
        }
        Assert.All(groups.Values, static remaining => Assert.Empty(remaining));
    }

    /// <summary>Groups stable spatial/UV corners without using display names or material output ordering as identity.</summary>
    /// <param name="position">The saved world position.</param>
    /// <param name="uv">The Blender UV coordinate.</param>
    /// <returns>An invariant rounded lookup key; every matched corner still receives a numerical tolerance check.</returns>
    private static string CornerKey(Vector3 position, Vector2 uv) => string.Create(CultureInfo.InvariantCulture,
        $"{(long)Math.Round(position.X * 1000)}/{(long)Math.Round(position.Y * 1000)}/{(long)Math.Round(position.Z * 1000)}/{(long)Math.Round(uv.X * 1000)}/{(long)Math.Round(uv.Y * 1000)}");

    /// <summary>Preserves winding while permitting cyclic corner rotations and writer-specific face ordering.</summary>
    /// <param name="corners">Expanded triangle corners in source or Blender loop order.</param>
    /// <returns>Sorted oriented triangle identities, retaining duplicates.</returns>
    private static List<string> OrientedTriangles(List<(Vector3 Position, Vector3 Normal, Vector2 Uv, Vector4 Color)> corners)
    {
        Assert.Equal(0, corners.Count % 3);
        var triangles = new List<string>(corners.Count / 3);
        for (var index = 0; index < corners.Count; index += 3)
        {
            var first = CornerKey(corners[index].Position, corners[index].Uv);
            var second = CornerKey(corners[index + 1].Position, corners[index + 1].Uv);
            var third = CornerKey(corners[index + 2].Position, corners[index + 2].Uv);
            var rotations = new[] { first + ";" + second + ";" + third, second + ";" + third + ";" + first,
                third + ";" + first + ";" + second };
            triangles.Add(rotations.Min(StringComparer.Ordinal)!);
        }
        triangles.Sort(StringComparer.Ordinal);
        return triangles;
    }

    /// <summary>Checks saved source identities and parent relationships through permissible primitive helper objects.</summary>
    /// <param name="source">The prepared source hierarchy and mesh instances.</param>
    /// <param name="dump">The actual reopened object graph.</param>
    private static void AssertHierarchy(ModelDocument source, JsonElement dump)
    {
        var objects = dump.GetProperty("objects").EnumerateArray().ToDictionary(
            static item => item.GetProperty("name").GetString()!, StringComparer.Ordinal);
        var parents = new Dictionary<int, int>();
        for (var index = 0; index < source.Nodes.Count; index++)
        {
            foreach (var child in source.Nodes[index].ChildNodeIndices)
            {
                parents.Add(child, index);
            }
        }
        for (var index = 0; index < source.Nodes.Count; index++)
        {
            if (source.Nodes[index].MeshIndex is not { } mesh)
            {
                continue;
            }
            for (var primitive = 0; primitive < source.Meshes[mesh].Primitives.Count; primitive++)
            {
                var sourceIndex = index;
                var primitiveIndex = primitive;
                var item = Assert.Single(objects.Values, value => value.GetProperty("type").GetString() == "MESH" &&
                    value.GetProperty("properties").GetProperty("mt_node_index").GetInt32() == sourceIndex &&
                    value.GetProperty("properties").GetProperty("mt_mesh_index").GetInt32() == mesh &&
                    value.GetProperty("properties").GetProperty("mt_primitive_index").GetInt32() == primitiveIndex);
                int? actualParent = null;
                var name = item.GetProperty("parent").GetString();
                while (name is not null)
                {
                    var parent = objects[name];
                    if (parent.GetProperty("properties").TryGetProperty("mt_node_index", out var identity) &&
                        identity.GetInt32() != index)
                    {
                        actualParent = identity.GetInt32();
                        break;
                    }
                    name = parent.GetProperty("parent").GetString();
                }
                Assert.Equal(parents.TryGetValue(index, out var expectedParent) ? expectedParent : (int?)null, actualParent);
            }
        }
    }

    /// <summary>Reads an actual bulk float array emitted by the maintained readback script.</summary>
    /// <param name="bulk">The bulk descriptor with values explicitly included.</param>
    /// <returns>The stored float lanes without rounding.</returns>
    private static float[] Values(JsonElement bulk) => bulk.GetProperty("values").EnumerateArray().Select(static value => value.GetSingle()).ToArray();

    /// <summary>Requires explicit external-tool configuration so ordinary portable tests never discover or start Blender.</summary>
    /// <returns>The fully qualified existing Blender executable path.</returns>
    private static string ConfiguredHelper()
    {
        var helper = Environment.GetEnvironmentVariable("NEVERSOFT_BLENDER_HELPER");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(helper) || !File.Exists(helper),
            "Set NEVERSOFT_BLENDER_HELPER to Blender 5.0 or newer for saved-file parity; no tool is started otherwise.");
        return Path.GetFullPath(helper);
    }

    /// <summary>Locates the existing script in an explicitly configured Shared root or the recorded consumer submodule.</summary>
    /// <returns>The maintained readback script path.</returns>
    private static string ReadbackScript()
    {
        var configured = Environment.GetEnvironmentVariable("MULTITOOL_SHARED_ROOT");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var script = Path.Combine(configured, "tools", "blender", "readback.py");
            Assert.True(File.Exists(script), "The configured Shared readback script does not exist.");
            return Path.GetFullPath(script);
        }
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var script = Path.Combine(directory.FullName, "shared", "Multitool.Shared", "tools", "blender", "readback.py");
            if (File.Exists(script))
            {
                return script;
            }
        }
        Assert.Fail("The exact consumer Shared checkout's maintained readback script was not located.");
        return string.Empty;
    }

    /// <summary>Hashes a protected fixture using an independent bounded file cursor.</summary>
    /// <param name="path">The original source or retained baseline.</param>
    /// <param name="cancellationToken">The owning test's cancellation token.</param>
    /// <returns>The exact current file digest.</returns>
    private static async Task<byte[]> HashAsync(string path, CancellationToken cancellationToken)
    {
        await using var input = File.OpenRead(path);
        return await SHA256.HashDataAsync(input, cancellationToken);
    }
}
