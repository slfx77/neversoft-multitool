using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psp;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

public sealed class PspGeLightingStateTests(TestPaths paths)
{
    private static readonly string[] ModelExtensions = [".skin.psp", ".mdl.psp", ".geom.psp", ".skin", ".mdl"];

    private static readonly string[] Builds =
    [
        "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)",
        "Tony Hawk's Project 8 (2006-10-15, PSP - Final)",
        "Tony Hawk's Project 8 (2007-2-17, PSP - Rev1)"
    ];

    [Fact]
    public void MaterialInfo_OmittedLightingStateIsUnknownNotDisabled()
    {
        var state = new PspGeMaterialInfo(null, null, null, null, null, null,
            null, null, null, null, null);
        Assert.Null(state.LightingEnable);
        Assert.Null(state.MaterialSpecularColor);
        Assert.Null(state.MaterialSpecularExponentRaw);
    }

    [Fact]
    public void DepthState_PreservesMissingExplicitAndOverriddenRegistersAcrossGroups()
    {
        var mesh = PspGeMeshFile.Parse(Build([], [Command(0x23, 1), Command(0xDE, 7), Command(0xE7, 0)],
            [Command(0xE7, 1)], [], [Command(0x23, 0), Command(0xDE, 6)], [Command(0xE7, 2)]));
        var materials = mesh.Scene.Materials.ToDictionary(material => material.Checksum);
        var draws = Assert.Single(mesh.Scene.Sectors).Meshes;
        var states = draws.Select(draw => materials[draw.MaterialChecksum].PspGe!).ToArray();
        Assert.Equal(new uint?[] { null, 1, 1, 1, 0, 0 }, states.Select(state => state.DepthTestEnable));
        Assert.Equal(new uint?[] { null, 7, 7, 7, 6, 6 }, states.Select(state => state.DepthFunction));
        Assert.Equal(new uint?[] { null, 0, 1, 1, 1, 2 }, states.Select(state => state.DepthWriteDisable));
        Assert.Equal(5, materials.Count);
        Assert.Equal(draws[2].MaterialChecksum, draws[3].MaterialChecksum);
        Assert.NotEqual(draws[0].MaterialChecksum, draws[1].MaterialChecksum);
    }

    [Fact]
    public void TextureLevel_PreservesMissingAndExplicitBiasAcrossDraws()
    {
        var mesh = PspGeMeshFile.Parse(Build([], [Command(0xC8, 0)], [Command(0xC8, 0xF80000)], []));
        var materials = mesh.Scene.Materials.ToDictionary(material => material.Checksum);
        var draws = Assert.Single(mesh.Scene.Sectors).Meshes;
        uint?[] expected = [null, 0, 0xF80000, 0xF80000];
        Assert.Equal(expected, draws.Select(draw => materials[draw.MaterialChecksum].PspGe!.TextureLevel));
        Assert.Equal(3, materials.Count);
        Assert.Equal(draws[2].MaterialChecksum, draws[3].MaterialChecksum);
    }

    [Fact]
    public void SpecularState_PreservesAbsentZeroAndIndependentWritesAcrossGroups()
    {
        var mesh = PspGeMeshFile.Parse(Build([], [Command(0x57, 0)], [],
            [Command(0x5B, 0)], [Command(0x57, 0x123456)], [],
            [Command(0x5B, 0x418000)], [Command(0x57, 0)], [Command(0x5B, 0)], []));
        var materials = mesh.Scene.Materials.ToDictionary(material => material.Checksum);
        var draws = Assert.Single(mesh.Scene.Sectors).Meshes;
        Assert.Equal(new uint?[] { null, 0, 0, 0, 0x123456, 0x123456, 0x123456, 0, 0, 0 },
            draws.Select(draw => materials[draw.MaterialChecksum].PspGe!.MaterialSpecularColor));
        Assert.Equal(new uint?[] { null, null, null, 0, 0, 0, 0x418000, 0x418000, 0, 0 },
            draws.Select(draw => materials[draw.MaterialChecksum].PspGe!.MaterialSpecularExponentRaw));
        Assert.Equal(6, materials.Count);
        Assert.NotEqual(draws[0].MaterialChecksum, draws[1].MaterialChecksum);
        Assert.Equal(draws[1].MaterialChecksum, draws[2].MaterialChecksum);
        Assert.NotEqual(draws[2].MaterialChecksum, draws[3].MaterialChecksum);
        Assert.NotEqual(draws[3].MaterialChecksum, draws[4].MaterialChecksum);
        Assert.Equal(draws[4].MaterialChecksum, draws[5].MaterialChecksum);
        Assert.NotEqual(draws[5].MaterialChecksum, draws[6].MaterialChecksum);
        Assert.NotEqual(draws[6].MaterialChecksum, draws[7].MaterialChecksum);
        Assert.Equal(draws[3].MaterialChecksum, draws[8].MaterialChecksum);
        Assert.Equal(draws[8].MaterialChecksum, draws[9].MaterialChecksum);
        Assert.All(draws.SelectMany(draw => draw.Vertices), vertex =>
            Assert.Equal(new Vector4(4 / 15f, 6 / 15f, 8 / 15f, 10 / 15f), vertex.Color));
    }

    [Theory]
    [InlineData(0x7F8000u)] // positive infinity if interpreted as a float
    [InlineData(0x800000u)] // negative zero
    [InlineData(0x7FC123u)] // noncanonical NaN payload
    public void SpecularExponent_RetainsRawBitsWithoutApplyingFloatPolicy(uint raw)
    {
        var mesh = PspGeMeshFile.Parse(Build([Command(0x5B, raw)]));
        Assert.Equal(raw, Assert.Single(mesh.Scene.Materials).PspGe!.MaterialSpecularExponentRaw);
    }

    [Fact]
    public void LightingState_DistinguishesAbsentZeroAndOneAndSurvivesDrawGroupEnds()
    {
        var mesh = PspGeMeshFile.Parse(Build([], [Command(0x17, 0)], [],
            [Command(0x17, 1)], [], [Command(0x17, 0)]));
        Assert.Equal(3, mesh.Scene.Materials.Length);
        var materials = mesh.Scene.Materials.ToDictionary(material => material.Checksum);
        var draws = Assert.Single(mesh.Scene.Sectors).Meshes;
        Assert.Equal(new uint?[] { null, 0, 0, 1, 1, 0 },
            draws.Select(draw => materials[draw.MaterialChecksum].PspGe!.LightingEnable));
        Assert.NotEqual(draws[0].MaterialChecksum, draws[1].MaterialChecksum);
        Assert.Equal(draws[1].MaterialChecksum, draws[2].MaterialChecksum);
        Assert.NotEqual(draws[2].MaterialChecksum, draws[3].MaterialChecksum);
        Assert.Equal(draws[3].MaterialChecksum, draws[4].MaterialChecksum);
        Assert.Equal(draws[1].MaterialChecksum, draws[5].MaterialChecksum);
        // Recording GE lighting does not fabricate a primary-lighting result.
        Assert.All(draws.SelectMany(draw => draw.Vertices), vertex =>
            Assert.Equal(new Vector4(4 / 15f, 6 / 15f, 8 / 15f, 10 / 15f), vertex.Color));
    }

    [Fact]
    public void LightingAndRgbDoubling_AreIndependentRegistersNotInferredFromOneAnother()
    {
        var mesh = PspGeMeshFile.Parse(Build(
            [Command(0x17, 1), Command(0xC9, 0x100)],
            [Command(0x17, 0), Command(0xC9, 0x10100)]));
        Assert.Equal(2, mesh.Scene.Materials.Length);
        Assert.Equal(1u, mesh.Scene.Materials[0].PspGe!.LightingEnable);
        Assert.Equal(0x100u, mesh.Scene.Materials[0].PspGe!.TextureFunction);
        Assert.Equal(0u, mesh.Scene.Materials[1].PspGe!.LightingEnable);
        Assert.Equal(0x10100u, mesh.Scene.Materials[1].PspGe!.TextureFunction);
        Assert.Empty(mesh.Textures);
    }

    [Theory]
    [InlineData(2u)]
    [InlineData(0xFFFFFFu)]
    public void InvalidLightingBoolean_IsNotHiddenByALaterValidWrite(uint invalid)
    {
        var bytes = Build([Command(0x17, invalid), Command(0x17, 0)]);
        Assert.False(PspGeMeshFile.TryInspect(bytes, out _, out var error));
        Assert.NotNull(error);
        Assert.Contains("17", error);
        Assert.Throws<InvalidDataException>(() => PspGeMeshFile.Parse(bytes));
    }

    [CorpusFact]
    public void NativeCorpus_RgbDoublingAlwaysUsesRuntimeLightingNotBakedPrimaryColors()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds unavailable");
        var accepted = 0;
        var rejected = 0;
        long vertices = 0;
        long draws = 0;
        var histogram = new Dictionary<(uint Texture, uint Function, uint Lighting), long>();
        var rawSpecular = new Dictionary<(uint Color, uint Exponent), long>();
        var parsedSpecular = new Dictionary<(uint Color, uint Exponent), long>();
        // These are scene/runtime state, not implicit hardware-zero defaults.
        // PPSSPP GPU/GPUState.h names the registers; VertexShaderGenerator.cpp
        // 495..516 shows how 53 selects vertex vs ambient/diffuse/specular input.
        int[] outsideAssetState =
        [
            0x18, 0x19, 0x1A, 0x1B, 0x1F, 0x20, 0x50, 0x51, 0x53,
            0x54, 0x55, 0x56, 0x58, 0x5C, 0x5D, 0x5E
        ];
        foreach (var build in Builds)
        {
            var root = Path.Combine(paths.SampleBuildsDir!, build);
            Assert.True(Directory.Exists(root), $"Missing PSP build: {build}");
            foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                         .Where(IsCandidate))
            {
                var bytes = File.ReadAllBytes(path);
                if (!PspGeMeshFile.TryParse(bytes, out var mesh))
                {
                    rejected++;
                    Assert.False(PspGeMeshFile.ContainsMagic(bytes));
                    continue;
                }

                Assert.NotNull(mesh);
                accepted++;
                vertices += mesh.Summary.VertexCount;
                var payload = mesh.Summary.PayloadOffset;
                var dl = checked(payload + (int)ReadU32(bytes, payload + 0x2C));
                var end = checked(dl + (int)ReadU32(bytes, payload + 0x30));
                var state = new uint?[256];
                var parsedDraws = mesh.Scene.Sectors.SelectMany(sector => sector.Meshes).ToArray();
                var materials = mesh.Scene.Materials.ToDictionary(material => material.Checksum);
                var drawIndex = 0;
                for (var offset = dl; offset < end; offset += 4)
                {
                    var word = ReadU32(bytes, offset);
                    var opcode = checked((int)(word >> 24));
                    var argument = word & 0xFFFFFF;
                    state[opcode] = argument;
                    if (opcode != 4 || (argument & 0xFFFF) == 0)
                    {
                        continue;
                    }

                    Assert.All(outsideAssetState, command => Assert.Null(state[command]));
                    Assert.NotNull(state[0x17]);
                    Assert.NotNull(state[0x1E]);
                    Assert.NotNull(state[0xC9]);
                    var profile = (state[0x1E]!.Value, state[0xC9]!.Value, state[0x17]!.Value);
                    histogram[profile] = histogram.GetValueOrDefault(profile) + 1;
                    var info = materials[parsedDraws[drawIndex++].MaterialChecksum].PspGe;
                    Assert.NotNull(info);
                    Assert.Equal(state[0x17], info.LightingEnable);
                    Assert.Equal(state[0x1E], info.TextureEnable);
                    Assert.Equal(state[0xC9], info.TextureFunction);
                    // Independent raw-word state walk over the same physical file,
                    // not the parser's material key or a retained census JSON.
                    Assert.NotNull(state[0x57]);
                    Assert.NotNull(state[0x5B]);
                    Assert.Equal(state[0x57], info.MaterialSpecularColor);
                    Assert.Equal(state[0x5B], info.MaterialSpecularExponentRaw);
                    var rawPair = (state[0x57]!.Value, state[0x5B]!.Value);
                    var parsedPair = (info.MaterialSpecularColor!.Value, info.MaterialSpecularExponentRaw!.Value);
                    rawSpecular[rawPair] = rawSpecular.GetValueOrDefault(rawPair) + 1;
                    parsedSpecular[parsedPair] = parsedSpecular.GetValueOrDefault(parsedPair) + 1;
                    draws++;
                }

                Assert.Equal(parsedDraws.Length, drawIndex);
            }
        }

        Assert.Equal(9509, accepted);
        Assert.Equal(543, rejected);
        Assert.Equal(6894277L, vertices);
        Assert.Equal(1023922L, draws);
        Assert.Equal(4, histogram.Count);
        Assert.Equal(1010341L, histogram[(1, 0x10100, 1)]);
        Assert.Equal(1593L, histogram[(0, 0x10100, 1)]);
        Assert.Equal(10943L, histogram[(1, 0x100, 0)]);
        Assert.Equal(1045L, histogram[(0, 0x100, 0)]);
        Assert.Equal(rawSpecular.OrderBy(pair => pair.Key), parsedSpecular.OrderBy(pair => pair.Key));
        Assert.Equal(draws, rawSpecular.Sum(pair => pair.Value));
        Assert.Equal(1014430L, rawSpecular.Where(pair => pair.Key.Color == 0).Sum(pair => pair.Value));
        Assert.Equal(9492L, rawSpecular.Where(pair => pair.Key.Color != 0).Sum(pair => pair.Value));
        Assert.Equal(1014430L, rawSpecular.Where(pair => pair.Key.Exponent == 0).Sum(pair => pair.Value));
        Assert.Equal(9492L, rawSpecular.Where(pair => pair.Key.Exponent != 0).Sum(pair => pair.Value));
    }

    private static bool IsCandidate(string path)
    {
        return ModelExtensions
            .Any(suffix => path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
    }

    private static byte[] Build(params uint[][] beforeDraws)
    {
        var commands = new List<uint> { Command(0x12, 0x11A), Command(0x1E, 0) };
        foreach (var extra in beforeDraws)
        {
            commands.AddRange(extra);
            commands.Add(Command(4, 0x30003));
            commands.Add(Command(0xFF, 0));
        }

        commands.Add(Command(0x0B, 0));
        const int dl = 0x60;
        var vb = dl + commands.Count * 4;
        var bytes = new byte[vb + beforeDraws.Length * 36];
        WriteU32(bytes, 0, PspGeMeshFile.Magic);
        WriteU32(bytes, 8, dl);
        WriteU32(bytes, 0x14, dl);
        WriteU32(bytes, 0x20, checked((uint)vb));
        WriteU32(bytes, 0x24, checked((uint)(beforeDraws.Length * 36)));
        WriteU32(bytes, 0x2C, dl);
        WriteU32(bytes, 0x30, checked((uint)(commands.Count * 4)));
        for (var i = 0; i < commands.Count; i++)
        {
            WriteU32(bytes, dl + i * 4, commands[i]);
        }

        for (var draw = 0; draw < beforeDraws.Length; draw++)
        {
            for (var vertex = 0; vertex < 3; vertex++)
            {
                var offset = vb + draw * 36 + vertex * 12;
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset + 4), 0xA864);
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(offset + 6), vertex == 1 ? (short)16 : (short)0);
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(offset + 10), vertex == 2 ? (short)16 : (short)0);
            }
        }

        return bytes;
    }

    private static uint Command(int opcode, uint argument)
    {
        return checked((uint)opcode << 24) | argument;
    }

    private static uint ReadU32(byte[] bytes, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset));
    }

    private static void WriteU32(byte[] bytes, int offset, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
    }
}
