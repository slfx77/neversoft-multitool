using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Independent display-list witnesses for the browser's custom RGB projection.
///     Standard glTF remains OPAQUE for these unsupported portable blend operations;
///     raw source alpha, fixed factors and the unapplied metadata must survive.
/// </summary>
public sealed class PspGeBlendProjectionContractTests(TestPaths paths)
{
    private static readonly char[] EntrySeparators = ['/', ':'];
    private static readonly string[] ModelExtensions = [".skin.psp", ".mdl.psp", ".geom.psp", ".skin", ".mdl"];
    private static readonly int[] ReservedHeaderOffsets = [28, 40, 52, 60];

    private const string Remix = "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";
    private const string Final = "Tony Hawk's Project 8 (2006-10-14, PSP - Final)";
    private const string Rev1 = "Tony Hawk's Project 8 (2007-2-16, PSP - Rev1)";
    private static readonly int[] RuntimeCommands = [0x23, 0x24, 0x27, 0x28, 0xD2, 0xDC, 0xDD, 0xDE, 0xE7, 0xE8, 0xE9];

    [Theory]
    [InlineData(Remix, "models/gameobjects/vc/luggage_pickup/luggage_pickup.mdl.psp",
        "7B7BEE38F70B3BBFE7DA848CD4DC3719E650B7F6A90500C09CE184966AE10177", 0xA2u, 1)]
    [InlineData(Final, "worlds/worldzones/z_hi/z_hi.pak/0000FF80.mdl",
        "24300893D9E14002D37950706DDBEC75A4D2D466A5B2215B231A9DA1C3EC7175", 0xA2u, 1)]
    [InlineData(Rev1, "worlds/worldzones/z_hi/z_hi.pak/0000FF80.mdl",
        "F2C67B10A16C26A7821E60BF50CC2FED91B12E15F28C0A99988C1B6C5646FD12", 0xA2u, 1)]
    [InlineData(Remix, "cutscenes/se_smallevent_satan.cut/JG_EyeGlows.geom.psp",
        "B380A0F53FD5BA82F3C9DF8CEA6A3827EDF738ED953487827FEC192A8E9D7A4C", 0xA2u, 2)]
    [InlineData(Remix, "cutscenes/ba_levelevent.cut/JOW_Shadow01.geom.psp",
        "33BC557FE5D2166AAF1CDEADDE739156E9CB7732A2C6FF50389CE924C52D6DF2", 0xAAu, 1)]
    [InlineData(Remix, "models/specialitems/flag/flag.skin.psp",
        "D4AAE83657667C6172B7EBD97320391FC942405B07330FC3A0749E46D5794D11", 0xAAu, 4)]
    [InlineData(Remix, "models/veh/veh_copperbike/veh_copperbike.mdl.psp",
        "6BCB04E0AF8019FB7F575E37FFAB12DC778685753A9A88FDBD7D847538FF7A34", 0xAAu, 128)]
    [InlineData(Remix, "cutscenes/sz_storm.cut/3841e9c4.geom.psp",
        "815CC796A1D4AE13030E6FEA47A617DE6F18451B54B5FFB478FF0E51DFE1D02A", 0x2AAu, 1)]
    [InlineData(Remix, "models/menu3d/sk5ed_menu3d/sk5ed_menu3d.mdl.psp",
        "A15CB267A1D008F5D03309C713397788BF377D578C6E502628F3CB0690378822", 0x2A2u, 9)]
    [InlineData(Remix, "cutscenes/ba_levelevent.cut/CS_After_ColumnTop.geom.psp",
        "80DA552E7EE6F7F447706C23CAA6285FC689A595B48428CDE0223596F1F406D4", 0x2Au, 2)]
    public void RealBlendWords_RetainRawAlphaAndPortableOpaqueFallback(
        string build, string relative, string sha256, uint blend, int expectedDraws)
    {
        var path = FixturePath(build, relative);
        var data = File.ReadAllBytes(path);
        Assert.Equal(sha256, Convert.ToHexString(SHA256.HashData(data)));
        var trace = ReadUniqueTrace(data);
        Assert.Equal(expectedDraws, trace.Draws.Count(draw => IsCustom(draw.State) && draw.State.Blend == blend));
        var parsed = PspGeMeshFile.Parse(data);
        AssertParsedMatchesRaw(data, trace, parsed, true);
        Assert.All(trace.Draws.Where(draw => IsCustom(draw.State)), draw => AssertSupportedSourceTuple(draw.State));

        var document = ParseDocument(path);
        var byChecksum = parsed.Scene.Materials.ToDictionary(material => material.Checksum);
        var nativeTextures = parsed.Textures.ToDictionary(texture => texture.Checksum);
        foreach (var material in document.Materials)
        {
            var metadata = Assert.Single(material.NativeMetadata.OfType<PspGeMaterialRenderMetadata>());
            Assert.Equal(byChecksum[metadata.Checksum].PspGe, metadata.State);
            Assert.Equal(Vector4.One, material.BaseColor); // FIX and source alpha are not baked into tint.
            if (IsCustom(metadata.State))
            {
                Assert.Equal(ModelAlphaMode.Opaque, material.AlphaMode);
                Assert.True(metadata.BlendUnapplied);
                Assert.True(metadata.AlphaTestUnapplied);
            }

            var bound = metadata.State is { TextureEnable: 1, MapMode: 0 };
            Assert.Equal(bound, metadata.BaseTextureBound);
            Assert.Equal(bound, material.TextureIndex.HasValue);
        }

        // Test raw palette/index alpha independently, then the complete unmodified
        // PNG and retained mip data. Generated images may be decoded but not bound.
        var checkedTextures = new HashSet<uint>();
        var meshes = parsed.Scene.Sectors.SelectMany(sector => sector.Meshes).ToArray();
        for (var i = 0; i < trace.Draws.Count; i++)
        {
            var passes = byChecksum[meshes[i].MaterialChecksum].Passes;
            if (passes.Length == 0 || !checkedTextures.Add(passes[0].TextureChecksum))
            {
                continue;
            }

            var native = nativeTextures[passes[0].TextureChecksum];
            Assert.Equal(ReadBasePixels(data, trace, trace.Draws[i]), native.Rgba);
            var textures = document.Textures.Where(item => item.NativeChecksum == native.Checksum).ToArray();
            Assert.NotEmpty(textures); // One resource may have separate portable wrap variants.
            foreach (var texture in textures)
            {
                using var image = Image.Load<Rgba32>(texture.PngBytes!);
                var pixels = new byte[image.Width * image.Height * 4];
                image.CopyPixelDataTo(pixels);
                Assert.Equal(native.Rgba, pixels);
                Assert.NotNull(texture.NativePspMipLevels);
                Assert.Equal(native.MipCount, texture.NativePspMipLevels.Count);
                for (var level = 0; level < native.MipCount; level++)
                {
                    Assert.Equal(native.MipLevels[level].Rgba, texture.NativePspMipLevels[level].Rgba);
                }
            }
        }

        // Triangulation can duplicate/drop source corners, but must never replace
        // their RGBA with fixed factors, reference alpha, or opaque coverage.
        foreach (var primitive in document.Meshes.SelectMany(mesh => mesh.Primitives))
        {
            var metadata = Assert.Single(document.Materials[primitive.MaterialIndex].NativeMetadata
                .OfType<PspGeMaterialRenderMetadata>());
            var sourceCorners = meshes.Where(mesh => mesh.MaterialChecksum == metadata.Checksum)
                .SelectMany(mesh => mesh.Vertices).Select(vertex => (vertex.Position, vertex.Color)).ToHashSet();
            Assert.All(primitive.Vertices, vertex => Assert.Contains((vertex.Position, vertex.Color), sourceCorners));
        }

        var (bytes, triangles) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.NotNull(bytes);
        Assert.True(triangles > 0);
        using var json = JsonDocument.Parse(bytes.AsMemory(20, checked((int)Read32(bytes, 12))));
        var emittedCustom = 0;
        var emittedGenerated = 0;
        var emittedUntextured = 0;
        foreach (var material in json.RootElement.GetProperty("materials").EnumerateArray())
        {
            var extras = material.GetProperty("extras");
            var state = extras.GetProperty("neversoftPspGeMaterial");
            var checksum = state.GetProperty("checksum").GetUInt32();
            var native = Assert.IsType<PspGeMaterialInfo>(byChecksum[checksum].PspGe);
            Assert.Equal("psp_ge_material", state.GetProperty("kind").GetString());
            AssertJsonWord(state, "alphaBlendEnable", native.AlphaBlendEnable);
            AssertJsonWord(state, "alphaTestEnable", native.AlphaTestEnable);
            AssertJsonWord(state, "alphaTest", native.AlphaTest);
            AssertJsonWord(state, "blend", native.Blend);
            AssertJsonWord(state, "blendFixA", native.BlendFixA);
            AssertJsonWord(state, "blendFixB", native.BlendFixB);
            if (!IsCustom(native))
            {
                continue;
            }

            emittedCustom++;
            Assert.False(material.TryGetProperty("alphaMode", out var mode) && mode.GetString() != "OPAQUE");
            Assert.False(material.TryGetProperty("alphaCutoff", out _));
            Assert.True(state.GetProperty("blendUnapplied").GetBoolean());
            Assert.True(state.GetProperty("alphaTestUnapplied").GetBoolean());
            var bound = native is { TextureEnable: 1, MapMode: 0 };
            Assert.Equal(bound, extras.TryGetProperty(PspGeMipChainExport.MaterialKey, out _));
            Assert.Equal(bound, material.TryGetProperty("pbrMetallicRoughness", out var pbr)
                                && pbr.TryGetProperty("baseColorTexture", out _));
            if (native.MapMode == 0x102)
            {
                emittedGenerated++;
            }

            if (native.TextureEnable == 0)
            {
                emittedUntextured++;
            }

            Assert.DoesNotContain(extras.EnumerateObject(),
                property => property.Name.Contains("Projection", StringComparison.Ordinal));
        }

        Assert.True(emittedCustom > 0);
        if (relative.Contains("/flag/", StringComparison.Ordinal))
        {
            Assert.True(emittedGenerated > 0);
        }

        if (relative.Contains("/veh_copperbike/", StringComparison.Ordinal))
        {
            Assert.True(emittedUntextured > 0);
        }
    }

    [Fact]
    public void FireballTemplate_HasOneRawBlendDrawButNoRenderableTriangles()
    {
        var path = FixturePath(Remix, "models/fireball/fireball.mdl.psp");
        var data = File.ReadAllBytes(path);
        Assert.Equal("3BEE408370A889E9CB4E174018EE898C4B0EAC61F3AFEE47D9448BBC32ADEC01",
            Convert.ToHexString(SHA256.HashData(data)));
        var trace = ReadUniqueTrace(data);
        var draw = Assert.Single(trace.Draws);
        Assert.Equal(4, draw.Count);
        Assert.Equal(0xAAu, draw.State.Blend);
        Assert.Equal(0u, draw.State.TextureEnable);
        AssertSupportedSourceTuple(draw.State);
        for (var vertex = 0; vertex < draw.Count; vertex++)
        {
            for (var axis = 0; axis < 3; axis++)
            {
                Assert.Equal((short)8, BinaryPrimitives.ReadInt16LittleEndian(
                data.AsSpan(draw.VertexOffset + vertex * draw.Stride + draw.Stride - 6 + axis * 2)));
            }
        }

        AssertParsedMatchesRaw(data, trace, PspGeMeshFile.Parse(data), true);
        Assert.Equal(0, ParseDocument(path).TriangleCount);
    }

    [CorpusFact]
    public void AllThreeBuilds_PinEveryCustomBlendTupleAndRuntimeOwnedDepthBoundary()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "PSP sample builds unavailable");
        var candidates = 0;
        var accepted = 0;
        var nonemptyDraws = 0;
        var customDraws = 0;
        var customFiles = 0;
        var textureBoundaries = new Dictionary<string, int>();
        var tuples = new Dictionary<string, int>();
        var profiles = new Dictionary<uint, int>();
        var buildCounts = new Dictionary<string, (int Files, int Draws)>();
        foreach (var build in new[] { Remix, Final, Rev1 })
        {
            var root = Path.Combine(paths.SampleBuildsDir!, build);
            Assert.True(Directory.Exists(root), "Missing PSP build: " + build);
            var filesInBuild = 0;
            var drawsInBuild = 0;
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Where(IsCandidate))
            {
                candidates++;
                var data = File.ReadAllBytes(file);
                if (data.AsSpan().IndexOf(new byte[] { 0xBE, 0xBA, 0xED, 0xC0 }) < 0)
                {
                    continue;
                }

                var trace = ReadUniqueTrace(data);
                accepted++;
                nonemptyDraws += trace.Draws.Count;
                AssertParsedMatchesRaw(data, trace, PspGeMeshFile.Parse(data), false);
                var local = 0;
                foreach (var draw in trace.Draws.Where(draw => IsCustom(draw.State)))
                {
                    var state = draw.State;
                    AssertSupportedSourceTuple(state);
                    local++;
                    Increment(profiles, state.Blend!.Value);
                    Increment(tuples, $"{build}/{Hex(state.Blend)}/{Hex(state.BlendFixA)}/{Hex(state.BlendFixB)}");
                    var textureBoundary = state switch
                    {
                        { TextureEnable: not 1 } => "untextured",
                        { MapMode: 0 } => "authored",
                        _ => "generated"
                    };
                    Increment(textureBoundaries, textureBoundary);
                }

                if (local == 0)
                {
                    continue;
                }

                filesInBuild++;
                drawsInBuild += local;
            }

            buildCounts.Add(build, (filesInBuild, drawsInBuild));
            customFiles += filesInBuild;
            customDraws += drawsInBuild;
        }

        Assert.Equal(10052, candidates);
        Assert.Equal(9509, accepted);
        Assert.Equal(1023922, nonemptyDraws);
        Assert.Equal(10576, customDraws);
        Assert.Equal(631, customFiles);
        Assert.Equal((485, 10160), buildCounts[Remix]);
        Assert.Equal((75, 212), buildCounts[Final]);
        Assert.Equal((71, 204), buildCounts[Rev1]);
        Assert.Equal(new[] { (0x2Au, 20), (0xAAu, 7181), (0xA2u, 2235), (0x2AAu, 347), (0x2A2u, 793) }
            .OrderBy(pair => pair.Item1), profiles.Select(pair => (pair.Key, pair.Value)).OrderBy(pair => pair.Key));
        Assert.Equal(4206, textureBoundaries["authored"]);
        Assert.Equal(6356, textureBoundaries["generated"]);
        Assert.Equal(14, textureBoundaries["untextured"]);
        Assert.Equal(ExpectedTuples().OrderBy(pair => pair.Key), tuples.OrderBy(pair => pair.Key));
    }

    private static Dictionary<string, int> ExpectedTuples()
    {
        // Each two-digit byte abbreviates the actual three equal RGB bytes.
        // Unused E0/E1 are pinned too: inherited values must not become factors.
        var result = new Dictionary<string, int>();
        Add(Remix, 0xAA, "1E/E1:40 19/FF:35 78/87:32 10/EF:1056 18/E7:1189 30/CF:311 29/D6:4 48/B7:1 "
                         + "0C/F3:543 20/DF:1184 40/BF:1119 28/D7:45 80/FF:2 14/EB:28 64/9B:56 20/FF:28 80/7F:8 "
                         + "7A/85:22 0E/F1:78 00/FF:36 12/ED:274 16/E9:10 06/F9:9 50/AF:39 3C/FF:45 44/FF:33 "
                         + "60/9F:8 6E/91:28 10/FF:778 5A/A5:46 18/FF:46 1A/E5:4");
        Add(Remix, 0xA2, "-/FF:1708 80/FF:2 10/FF:26 00/FF:36 40/FF:31 20/FF:19 18/FF:21 0C/FF:16 30/FF:2 16/FF:2");
        Add(Remix, 0x2A2, "-/FF:753 10/FF:25 00/FF:15");
        Add(Remix, 0x2AA, "28/FF:312 22/FF:13 19/FF:20 1E/FF:1 0F/FF:1");
        Add(Remix, 0x2A, "00/-:2 00/FF:18");
        Add(Final, 0xAA, "4D/B2:22");
        Add(Final, 0xA2, "-/FF:190");
        Add(Rev1, 0xAA, "4D/B2:22");
        Add(Rev1, 0xA2, "-/FF:182");
        return result;

        void Add(string build, uint df, string entries)
        {
            foreach (var entry in entries.Split(' '))
            {
                var fields = entry.Split(EntrySeparators);

                static string Expand(string value)
                {
                    return value == "-" ? "absent" : value + value + value;
                }

                result.Add($"{build}/{df:X6}/{Expand(fields[0])}/{Expand(fields[1])}", int.Parse(fields[2]));
            }
        }
    }

    private string FixturePath(string build, string relative)
    {
        Assert.SkipWhen(paths.SampleBuildsDir == null, "PSP sample builds unavailable");
        var path = Path.Combine(paths.SampleBuildsDir!, build, "PSP_GAME", "USRDIR", "datap", relative);
        Assert.SkipWhen(!File.Exists(path), "PSP blend witness unavailable: " + relative);
        return path;
    }

    private static ModelDocument ParseDocument(string path)
    {
        return new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(path),
            FileName = Path.GetFileName(path),
            OutputStem = "blend-witness",
            SourceKind = ModelSourceKind.XbxScene
        });
    }

    private static bool IsCandidate(string path)
    {
        return ModelExtensions
            .Any(suffix => path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsCustom(PspGeMaterialInfo state)
    {
        return state.AlphaBlendEnable == 1 && state.Blend != 0x32;
    }

    private static string Hex(uint? value)
    {
        return value?.ToString("X6") ?? "absent";
    }

    private static void Increment<T>(Dictionary<T, int> counts, T key) where T : notnull
    {
        counts[key] = counts.GetValueOrDefault(key) + 1;
    }

    private static void AssertSupportedSourceTuple(PspGeMaterialInfo state)
    {
        Assert.Equal(1u, state.AlphaBlendEnable);
        Assert.Equal(1u, state.AlphaTestEnable);
        Assert.NotNull(state.AlphaTest);
        Assert.Equal(0xFF0007u, state.AlphaTest.Value & 0xFF0007u);
        Assert.Contains(state.Blend, new uint?[] { 0xAA, 0xA2, 0x2A2, 0x2AA, 0x2A });
        var df = state.Blend!.Value;
        if ((df & 15) == 10)
        {
            Assert.NotNull(state.BlendFixA);
        }

        if (((df >> 4) & 15) == 10)
        {
            Assert.NotNull(state.BlendFixB);
        }

        if (df is 0xA2 or 0x2A2 or 0x2AA)
        {
            Assert.Equal(0xFFFFFFu, state.BlendFixB);
        }

        if (df == 0x2A)
        {
            Assert.Equal(0u, state.BlendFixA);
        }

        if (df == 0xAA)
        {
            Assert.True(state.BlendFixB == 0xFFFFFF || (state.BlendFixA ^ state.BlendFixB) == 0xFFFFFF);
        }
    }

    private static void AssertJsonWord(JsonElement state, string name, uint? expected)
    {
        var actual = state.GetProperty(name);
        if (expected.HasValue)
        {
            Assert.Equal(expected.Value, actual.GetUInt32());
        }
        else
        {
            Assert.Equal(JsonValueKind.Null, actual.ValueKind);
        }
    }

    private static void AssertParsedMatchesRaw(byte[] data, RawTrace trace, PspGeMeshFile parsed,
        bool checkVertexColors)
    {
        Assert.Equal(trace.Payload, parsed.Summary.PayloadOffset);
        Assert.All(RuntimeCommands, command => Assert.DoesNotContain(command, trace.Commands));
        var states = parsed.Scene.Materials.ToDictionary(material => material.Checksum,
            material => Assert.IsType<PspGeMaterialInfo>(material.PspGe));
        var meshes = parsed.Scene.Sectors.SelectMany(sector => sector.Meshes).ToArray();
        Assert.Equal(trace.Draws.Count, meshes.Length);
        for (var i = 0; i < meshes.Length; i++)
        {
            var draw = trace.Draws[i];
            Assert.Equal(draw.State, states[meshes[i].MaterialChecksum]);
            Assert.Equal(draw.Count, meshes[i].Vertices.Length);
            if (!checkVertexColors)
            {
                continue;
            }

            for (var vertex = 0; vertex < draw.Count; vertex++)
            {
                var rgba = BinaryPrimitives.ReadUInt16LittleEndian(
                    data.AsSpan(draw.VertexOffset + vertex * draw.Stride + draw.ColorOffset));
                Assert.Equal(new Vector4((rgba & 15) / 15f, ((rgba >> 4) & 15) / 15f,
                    ((rgba >> 8) & 15) / 15f, (rgba >> 12) / 15f), meshes[i].Vertices[vertex].Color);
            }
        }
    }

    private static byte[] ReadBasePixels(byte[] data, RawTrace trace, RawDraw draw)
    {
        var texture = Assert.IsType<RawTexture>(draw.Texture);
        var result = new byte[texture.Width * texture.Height * 4];
        var rowBytes = texture.Pitch * (texture.Format == 4 ? 4 : 8) / 8;
        for (var y = 0; y < texture.Height; y++)
        {
            for (var x = 0; x < texture.Width; x++)
            {
                var byteX = texture.Format == 4 ? x / 2 : x;
                var tiled = y / 8 * (rowBytes / 16) * 128 + byteX / 16 * 128 + y % 8 * 16 + byteX % 16;
                var packed = data[trace.TextureBlob + texture.Address + tiled];
                var index = texture.Format == 4 ? (packed >> ((x & 1) * 4)) & 15 : packed;
                Assert.True(index * 4 + 4 <= texture.PaletteBytes);
                data.AsSpan(trace.TextureBlob + texture.Palette + index * 4, 4)
                    .CopyTo(result.AsSpan((y * texture.Width + x) * 4));
            }
        }

        return result;
    }

    // Raw oracle: locate and walk serialized words independently of the production
    // locator, state accumulator, layout decoder, texture decoder and exporter.
    // PspGeMaterialInfo is only an equality container for the observed raw words.
    private static RawTrace ReadUniqueTrace(byte[] data)
    {
        var found = new List<RawTrace>();
        for (var offset = 0; offset <= data.Length - 64; offset += 4)
        {
            if (Read32(data, offset) != 0xC0EDBABE)
            {
                continue;
            }

            try
            {
                found.Add(ReadTrace(data, offset));
            }
            catch (InvalidDataException)
            {
                // This candidate is not a complete trace; continue scanning other offsets.
            }
            catch (OverflowException)
            {
                // This candidate is not a complete trace; continue scanning other offsets.
            }
            catch (ArgumentOutOfRangeException)
            {
                // This candidate is not a complete trace; continue scanning other offsets.
            }
        }

        return Assert.Single(found);
    }

    private static RawTrace ReadTrace(byte[] data, int payload)
    {
        int Header(int offset)
        {
            return checked((int)Read32(data, checked(payload + offset)));
        }

        var first = Header(8);
        var texture = Header(20);
        var textureBytes = Header(24);
        var vb = Header(32);
        var vbBytes = Header(36);
        var dl = Header(44);
        var dlBytes = Header(48);
        Require(ReservedHeaderOffsets.All(offset => Header(offset) == 0));
        Require(first >= 96 && first <= texture && first % 16 == 0 && texture % 16 == 0);
        Require(vb % 4 == 0 && dl % 4 == 0 && dlBytes % 4 == 0);
        Require(checked(texture + textureBytes) == dl && checked(dl + dlBytes) == vb);
        Require(checked(payload + vb + vbBytes) <= data.Length && (payload != 0 || vb + vbBytes == data.Length));
        var registers = new uint?[256];
        var commands = new HashSet<int>();
        var draws = new List<RawDraw>();
        var group = 0;
        var completed = 0;
        int? palette = null;
        var paletteBytes = 0;
        for (var offset = dl; offset < dl + dlBytes; offset += 4)
        {
            var word = Read32(data, checked(payload + offset));
            var command = (int)(word >> 24);
            var argument = word & 0xFFFFFF;
            registers[command] = argument;
            commands.Add(command);
            if (command == 0xC4)
            {
                palette = registers[0xB0] is { } address ? checked((int)address) : null;
                paletteBytes = checked((int)argument * 32);
            }

            if (command == 255)
            {
                completed = checked(completed + Align4(group));
                group = 0;
            }

            if (command != 4)
            {
                continue;
            }

            Require(registers[0x12].HasValue && ((argument >> 16) & 7) is 3 or 4);
            var vtype = registers[0x12]!.Value;
            var tc = (int)(vtype & 3);
            var normal = (int)((vtype >> 5) & 3);
            var wf = (int)((vtype >> 9) & 3);
            Require(tc is 0 or 2 && ((vtype >> 2) & 7) == 6 && normal is 0 or 1
                    && ((vtype >> 7) & 3) == 2 && wf is 0 or 1 && ((vtype >> 11) & 3) == 0
                    && ((vtype >> 18) & 7) == 0 && (vtype & 0xFFE22000) == 0);
            var weights = wf == 0 ? 0 : (int)((vtype >> 14) & 7) + 1;
            var colorOffset = (weights + 1) / 2 * 2 + (tc == 0 ? 0 : 4);
            var stride = (colorOffset + 2 + (normal == 0 ? 0 : 3) + 1) / 2 * 2 + 6;
            var count = (int)(argument & 65535);
            Require(checked(completed + group + count * stride) <= vbBytes);
            if (count != 0)
            {
                uint? R(int commandNumber)
                {
                    return registers[commandNumber];
                }

                var state = new PspGeMaterialInfo(R(0x1D), R(0x1E), R(0x21), R(0x22), R(0xC9), R(0xC6), R(0xC7),
                    R(0xDB), R(0xDF), R(0xE0), R(0xE1), R(0xC0), R(0xC1), R(0x9B), R(0xC2), R(0x17),
                    R(0x57), R(0x5B));
                RawTexture? image = null;
                if (state.TextureEnable == 1)
                {
                    Require(R(0xC3) is 4 or 5 && R(0xB8).HasValue && R(0xA8).HasValue && R(0xA0).HasValue &&
                            palette.HasValue);
                    var format = checked((int)R(0xC3)!.Value);
                    var alignment = format == 4 ? 32 : 16;
                    var dimensions = R(0xB8)!.Value;
                    image = new RawTexture(format, 1 << (int)(dimensions & 15), 1 << (int)((dimensions >> 8) & 15),
                        Math.Max(alignment, (int)R(0xA8)!.Value & 0x7FF & ~(alignment - 1)),
                        checked((int)R(0xA0)!.Value), palette!.Value, paletteBytes);
                }

                draws.Add(new RawDraw(state, count, checked(payload + vb + completed + group), stride, colorOffset,
                    image));
            }

            group = checked(group + count * stride);
        }

        Require(checked(completed + Align4(group)) == vbBytes);
        return new RawTrace(payload, checked(payload + texture), draws, commands);
    }

    private static uint Read32(byte[] data, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));
    }

    private static int Align4(int value)
    {
        return checked((value + 3) / 4 * 4);
    }

    private static void Require(bool condition)
    {
        if (!condition)
        {
            throw new InvalidDataException("Raw PSP witness grammar mismatch");
        }
    }

    private sealed record RawTrace(int Payload, int TextureBlob, List<RawDraw> Draws, HashSet<int> Commands);

    private sealed record RawDraw(
        PspGeMaterialInfo State,
        int Count,
        int VertexOffset,
        int Stride,
        int ColorOffset,
        RawTexture? Texture);

    private sealed record RawTexture(
        int Format,
        int Width,
        int Height,
        int Pitch,
        int Address,
        int Palette,
        int PaletteBytes);
}