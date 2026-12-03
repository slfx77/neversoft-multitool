using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Texture.RenderWare;
using NeversoftMultitool.Tests.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class RwBspMaterialProgramTests(TestPaths paths)
{
    [CorpusFact]
    public void FoundryHardwarePipelineBindsEveryTexturedMaterialToUvZero()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)", "Foun.bsp");
        Assert.SkipWhen(path is null || !File.Exists(Path.ChangeExtension(path, ".tex")), "Retail Foundry BSP/TEX unavailable.");
        var source = new RenderWareBspNativeSource(RwBspFile.Parse(path!), null)
        {
            TextureDictionary = new RwPs2TextureDictionary(File.ReadAllBytes(Path.ChangeExtension(path, ".tex")!), allowWorldMipmaps: true)
        };
        var programs = RwBspMaterialProgram.Prepare(source, TestContext.Current.CancellationToken);
        Assert.Equal(Enumerable.Range(0, 264), programs.Select(p => p.MaterialIndex));
        Assert.Equal([195, 39, 26, 4], Enum.GetValues<RwBspColorEquation>().Select(mode => programs.Count(p => p.Rgb == mode)));
        Assert.Equal(64, programs.Count(p => p.Queue!.LatePhase));
        Assert.Equal(29, programs.Count(p => p.Queue!.MasksDepthWrites));
        Assert.All(programs, p => Assert.Null(p.UnsupportedReason));
        var halfTintMaterial = programs.First(p =>
            (p.Material.R, p.Material.G, p.Material.B, p.Material.A) == (128, 128, 128, 255));
        Assert.Equal(new Vector4(0.501960814f, 0.501960814f, 0.501960814f, 0.502352953f), halfTintMaterial.VertexColorScale);
        Assert.All(source.World.Sections, sector => Assert.True(sector.UsesDefaultMaterialPipeline));
        var flagged = programs.Where(p => p.Material.NeversoftMaterial!.Slot0.Texture?.Flags0 == 1).ToArray();
        Assert.Equal([3, 46, 60, 181, 224], flagged.Select(p => p.MaterialIndex));
        Assert.All(programs.Where(p => p.Material.BspTextureFlag == 1), p => Assert.Equal(0, p.TextureCoordinateSet));
        Assert.All(flagged, p =>
        {
            Assert.NotNull(p.Raster);
            Assert.Equal(RwBspUvMode.Stationary, p.Uv!.Mode);
        });
        Assert.Equal([1, 241, 18], new byte[] { 1, 2, 6 }.Select(mode => programs.Count(p => p.Sampler?.FilterMode == mode)));
        Assert.All(programs.Where(p => p.MaximumMipLevel > 0), p => Assert.Equal(p.MaximumMipLevel + 1, p.Raster!.MipChain.Count));
        Assert.All(programs.Where(p => p.Sampler is not null), p =>
        {
            var registers = Assert.IsType<RwBspSamplingRegisters>(p.SamplingRegisters);
            Assert.Equal(0xFC0UL, registers.Tex1 >> 32); // Signed K = -4 in the retail header.
            Assert.Equal(0UL, (registers.Tex1 >> 19) & 3);
            Assert.Equal((ulong)p.MaximumMipLevel, (registers.Tex1 >> 2) & 7);
            var filter = p.Sampler!.FilterMode switch { 1 => 0UL, 2 => 0x60UL, _ => 0x160UL };
            Assert.Equal(filter, registers.Tex1 & 0x1E0UL);
            Assert.Equal(p.Sampler.AddressU == 3 ? 1UL : 0UL, registers.Clamp & 3);
            Assert.Equal(p.Sampler.AddressV == 3 ? 4UL : 0UL, registers.Clamp & 12);
        });
        Assert.Equal(14, programs.Count(p => p.Uv?.Mode == RwBspUvMode.Clock));
        Assert.Equal(7, programs.Count(p => p.Uv?.Mode == RwBspUvMode.CameraOrientation));
        Assert.Equal(new Vector2(0, 0.25f), programs[83].Uv!.Evaluate(1250, Vector3.UnitZ));
        Assert.Equal(new Vector2(1, 0), programs[253].Uv!.Evaluate(0, Vector3.UnitX));

        Assert.False(RwBspMaterialProgram.PassesAlphaTest(0));
        Assert.True(RwBspMaterialProgram.PassesAlphaTest(1));
        Assert.Equal(9, programs[0].BlendChannel(9, 66, 40));
        Assert.Equal(37, programs[92].BlendChannel(9, 66, 64));
        Assert.Equal(255, programs[190].BlendChannel(200, 80, 0));
        Assert.Equal(129, programs[244].BlendChannel(3, 131, 1)); // 131 + ((-3 * 65) >> 7)

        // One additional active material-effects sector using slot 3 must disqualify that shared
        // program, including its ordinary-sector uses, without disqualifying the other four materials.
        var mixed = new RwBspWorld
        {
            FormatFlags = source.World.FormatFlags, Materials = source.World.Materials,
            TotalTriangles = source.World.TotalTriangles + 1, TotalVertices = source.World.TotalVertices + 3,
            Sections = [.. source.World.Sections, new RwBspSection
            {
                MatListWindowBase = 0, Vertices = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY],
                Normals = null, UVs = null, Colors = null, Triangles = [new RwTriangle(0, 1, 2, 3)],
                UsesDefaultMaterialPipeline = false, SourceBinMesh = new RwBinMesh(0, 3, [new RwBinMeshBatch(3, [0, 1, 2])])
            }]
        };
        var withOverride = RwBspMaterialProgram.Prepare(new(mixed, null) { TextureDictionary = source.TextureDictionary },
            TestContext.Current.CancellationToken);
        var refusal = Assert.Single(withOverride, p => p.UnsupportedReason is not null);
        Assert.Equal(3, refusal.MaterialIndex);
        Assert.Null(refusal.TextureCoordinateSet);
        Assert.Null(refusal.SamplingRegisters);
        Assert.Contains("sector pipeline", refusal.UnsupportedReason);
    }

    [Theory]
    [InlineData(0, 0, 0, true)]
    [InlineData(1, 4, 0, true)]
    [InlineData(1, 4, 1, false)]
    [InlineData(1, 3, 0, false)]
    [InlineData(2, 4, 0, false)]
    public void SectorEffectOverrideIsReadWithinItsOwner(int count, int length, byte value, bool expected)
    {
        var payload = Enumerable.Repeat(value, length).ToArray();
        var record = RwNeversoftMaterialFixture.Plugin(payload, type: 0x120);
        var bytes = RwNeversoftMaterialFixture.Extension(Enumerable.Repeat(record, count).SelectMany(r => r).ToArray());
        Assert.Equal(expected, RwBspSectionExtensions.Read(bytes, 0, bytes.Length, 0, 0).UsesDefaultMaterialPipeline);
    }

    [Fact]
    public void ClockMotionUsesBothPhasesAndFrequencies()
    {
        var motion = new RwBspUvMotion(RwBspUvMode.Clock, new Vector4(0, 0, 0.5f, 0.75f), new Vector4(0, 0.5f, 1, 1));
        var result = motion.Evaluate(250, Vector3.Zero);
        Assert.Equal(0.5f, result.X, 5);
        Assert.Equal(-0.75f, result.Y, 5);
    }
}
