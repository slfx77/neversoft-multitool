// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Ps2WorldzoneGroupScheduleTests(TestPaths paths)
{
    private const uint TextureType = 0x8BFA5E8E;
    private const uint ModelType = 0x7EA7357B;
    private static readonly int[] ExpectedRawFacade = [2299, 2373, 2860];
    private static readonly int[] ExpectedScheduledFacade = [2860, 2299, 2373];
    private static readonly uint[] ExpectedSlots = [6, 8, 9];
    private static readonly uint[] ExpectedGroupKeys = [0x0CD2FA58, 0xE2DC9B74, 0x726386E5];
    private static readonly ulong[] ExpectedTex0 = [0x2007EBA4CD40BAD0, 0x2017ED855540B830, 0x2006B365D930ABE0];

    [Fact]
    public void SourceRunsSortByPriorityThenOneBasedSlotAndKeepEveryEqualSlotStable()
    {
        // Repeated owner A is separated first by an unknown draw, then by a different member
        // and finally by the same member name from a different package.
        Ps2WorldzonePreparedDraw[] draws =
        [
            Draw(0, new(0, "A", 9, 4)), Draw(1, new(0, "A", 2, 4)), Draw(2, new(0, "A", 2, 4)),
            Draw(3, new(0, "A", 8, -1)), Draw(4, null), Draw(5, new(0, "A", 1, -99)),
            Draw(6, new(0, "B", 1, 0)), Draw(7, new(0, "A", 1, -100)),
            Draw(8, new(1, "A", 1, 0)), Draw(9, new(0, "A", 1, -101))
        ];
        int[] expected = [3, 1, 2, 0, 4, 5, 6, 7, 8, 9];

        var ordered = Ps2WorldzoneGroupSchedule.Order(draws, TestContext.Current.CancellationToken);

        Assert.Equal(expected, ordered.Select(static draw => draw.DrawOrdinal));
        for (var index = 0; index < expected.Length; index++)
        {
            Assert.Same(draws[expected[index]], ordered[index]);
        }
        Assert.Equal(Enumerable.Range(0, draws.Length), draws.Select(static draw => draw.DrawOrdinal));
    }

    [Fact]
    public void PreCanceledSelectionNeverPublishesAScheduleOrSourceMap()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() => Ps2WorldzoneGroupSchedule.Order([], cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => Ps2WorldzoneGroupSources.Read([], 0, cancellation.Token));
    }

    [Fact]
    public void OneBasedPrimarySlotNeedsACompletePlainFiniteOwnerTable()
    {
        const int header = 8;
        const int first = header + 16;
        const int second = first + 80;
        var data = new byte[header + 16 + 2 * 80 + 2 * 64];
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(first + 4), 25);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(second + 4), -1.5f);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(first + 60), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(second + 60), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(second + 64), 1);

        ZoneTextureGroup? Read(uint slot) => ZoneTextureGroup.Read(data, header, 2, 2, 3, "owner", slot);

        Assert.Equal(new ZoneTextureGroup(3, "owner", 1, 25), Read(1));
        Assert.Equal(new ZoneTextureGroup(3, "owner", 2, -1.5f), Read(2));
        Assert.Null(Read(0));
        Assert.Null(Read(3));
        Assert.Null(ZoneTextureGroup.Read(data[..^1], header, 2, 2, 3, "owner", 1));
        // Santa Monica slot 17 carries flag 4, independent of the sorter's regroup bit 8.
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(second + 12), 4);
        Assert.Equal(new ZoneTextureGroup(3, "owner", 1, 25), Read(1));
        Assert.Equal(new ZoneTextureGroup(3, "owner", 2, -1.5f), Read(2));
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(second + 4), 25);
        Assert.Equal(new ZoneTextureGroup(3, "owner", 1, 25), Read(1));
        Assert.Equal(new ZoneTextureGroup(3, "owner", 2, 25), Read(2));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(second + 12), 8);
        Assert.Null(Read(1));
        Assert.Null(Read(2));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(second + 12), 0);
        Assert.Equal(new ZoneTextureGroup(3, "owner", 1, 25), Read(1));
        // Invalid priorities and ranges remain owner-wide structural failures.
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(second + 4), float.NaN);
        Assert.Null(Read(1));
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(second + 4), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(second + 64), uint.MaxValue);
        Assert.Null(Read(1));
    }

    [Fact]
    public void ParentChecksumResolvesOnlyToUniqueEarlierResidentTexture()
    {
        var owner = Entry(TextureType, 128, 0x77);
        var unrelated = Entry(TextureType, 160, 0x88);
        var model = Entry(ModelType, 256, 0x99, parent: 0x77);
        var token = TestContext.Current.CancellationToken;
        var owners = Ps2WorldzoneGroupSources.Read([owner, unrelated, model], 512, token);

        var match = Assert.Single(owners);
        Assert.Equal(256L, match.Key);
        Assert.Equal(128L, match.Value);
        Assert.Empty(Ps2WorldzoneGroupSources.Read([model, owner], 512, token));
        Assert.Empty(Ps2WorldzoneGroupSources.Read([owner, Entry(TextureType, 160, 0x77), model], 512, token));
        Assert.Empty(Ps2WorldzoneGroupSources.Read([owner, Entry(TextureType, 128, 0x88), model], 512, token));
        Assert.Empty(Ps2WorldzoneGroupSources.Read([owner, Entry(ModelType, 256, 0x88), model], 512, token));
        Assert.Empty(Ps2WorldzoneGroupSources.Read([Entry(TextureType, 505, 0x77), model], 512, token));
        Assert.Empty(Ps2WorldzoneGroupSources.Read([Entry(TextureType, 128, 0x77, companion: true), model], 512, token));
        Assert.Empty(Ps2WorldzoneGroupSources.Read([Entry(ModelType, 128, 0x77), model], 512, token));
    }

    [Fact]
    public void HexModelNameAloneCannotClaimTheGroupOfAPhysicalModel()
    {
        // One plain primary with one 1×1 CT32 texture, followed by its DMA tag and pixel.
        var texture = new byte[512];
        BinaryPrimitives.WriteUInt32LittleEndian(texture, 0x00010006);
        texture[4] = 1;
        texture[8] = 0xA0;
        texture[12] = 0xC0;
        texture[0x10 + 60] = 1;
        texture[0x60] = 1;
        texture[0x60 + 0x2C] = 4;
        BinaryPrimitives.WriteUInt32LittleEndian(texture.AsSpan(0xA0), 0x10000006);
        texture[0xB0] = 1;
        texture[0xB8] = 0x0E;
        texture[0xC3] = 128;
        Assert.True(ZoneTextureCatalog.TryBuild([new ZoneTextureCatalog.ZoneTexSource("owner.stex", texture, true)],
            out var catalog, retainNativeTextures: true));
        Assert.NotNull(catalog);
        var preparation = new Ps2WorldzoneNativePreparation(1, catalog, TestContext.Current.CancellationToken);
        preparation.SetGroupSources([Entry(TextureType, 0, 0x77), Entry(ModelType, 256, 0x99, 0x77)], 512);
        var scene = new Ps2GeomScene
        {
            Leaves = [new Ps2GeomLeaf { GroupChecksum = 1, Vertices = [default, default, default] }]
        };

        preparation.Append(scene, "00000100", [], static _ => null, null, "world");
        preparation.Append(scene, "00000100", [], static _ => null, null, "world", physicalMdlOffset: 256);
        var draws = preparation.Complete("test", WorldzoneTimeOfDay.Day).Draws;

        Assert.Collection(draws, static draw => Assert.Null(draw.SubmissionGroup),
            static draw => Assert.Equal(new ZoneTextureGroup(0, "owner.stex", 1, 0), draw.SubmissionGroup));
    }

    [CorpusFact]
    public void SantaMonicaThreeCoincidentFacadePassesUseTheirOriginalTextureOwnerAndKeepAllTriangles()
    {
        var path = paths.FindSampleFile("Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)", "z_sm.pak.ps2");
        Assert.SkipWhen(path is null, "THAW PS2 Santa Monica source is unavailable.");
        var bytes = File.ReadAllBytes(path);
        var token = TestContext.Current.CancellationToken;
        const int textureOffset = 0x9F3B0;
        var entries = PakArchive.GetTypedEntries(bytes);
        var mdl = Assert.Single(entries, static entry => entry.Entry.Offset == 0x3A11E0);
        var tex = Assert.Single(entries, static entry => entry.Entry.Offset == textureOffset);
        Assert.Equal(0xE4645380u, mdl.Entry.PakParentChecksum);
        Assert.Equal(mdl.Entry.PakParentChecksum, tex.Entry.PakAssetChecksum);
        var source = new Ps2WorldzoneNativeSource(new BufferedAssetSource(path, "z_sm.pak.ps2", bytes));
        var scene = source.Prepare(bytes, WorldzoneTimeOfDay.Day, 0.0254f, token: token);

        var facade = scene.Draws.Where(static draw =>
            draw.Id.MdlName == "003A11E0" && draw.Id.LeafIndex is 2299 or 2373 or 2860).ToArray();
        Assert.Equal(ExpectedRawFacade, facade.OrderBy(static draw => draw.DrawOrdinal)
            .Select(static draw => draw.Id.LeafIndex));
        Assert.Equal(ExpectedScheduledFacade, facade.Select(static draw => draw.Id.LeafIndex));
        Assert.Equal(0x800E8F9Fu, facade[0].State.TextureChecksum);
        Assert.Equal(Enumerable.Range(0, scene.Draws.Count), scene.Draws.Select(static draw => draw.DrawOrdinal).Order());
        Assert.Equal(scene.Draws.Count, scene.Draws.Select(static draw => draw.Id).Distinct().Count());
        var vertices = facade[0].Vertices.ToArray().Select(static vertex => vertex.Position).ToArray();
        var indices = facade[0].Indices.ToArray();
        Assert.Equal(16, vertices.Length);
        Assert.Equal(30, indices.Length);
        for (var index = 0; index < facade.Length; index++)
        {
            var draw = facade[index];
            var group = Assert.IsType<ZoneTextureGroup>(draw.SubmissionGroup);
            Assert.Equal(0, group.Source);
            Assert.EndsWith("::0009F3B0", group.Member, StringComparison.Ordinal);
            Assert.Equal(ExpectedSlots[index], group.Slot);
            Assert.Equal(0f, group.Priority);
            var primary = textureOffset + 16 + ((int)group.Slot - 1) * 80;
            Assert.Equal(ExpectedGroupKeys[index], BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(primary + 8)));
            Assert.Equal(group.Priority, BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(primary + 4)));
            Assert.Equal(ExpectedTex0[index], draw.State.Tex0);
            Assert.Equal(vertices, draw.Vertices.ToArray().Select(static vertex => vertex.Position));
            Assert.Equal(indices, draw.Indices.ToArray());
        }
    }

    [CorpusFact]
    public void SantaMonicaNetFlagFourGroupKeepsTheGrassAndMudPassesInOriginalSlotOrder()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Retail builds unavailable.");
        var path = Path.Combine(paths.SampleBuildsDir!, "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)",
            "DATAP", "worlds", "worldzones", "z_sm", "z_sm_net.pak.ps2");
        Assert.SkipWhen(!File.Exists(path), "THAW PS2 Santa Monica net source is unavailable.");
        var bytes = File.ReadAllBytes(path);
        const int owner = 0x4ACC0;
        static int Primary(int slot) => owner + 16 + (slot - 1) * 80;
        Assert.Equal(1500f, BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(Primary(15) + 4)));
        Assert.Equal(1500f, BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(Primary(17) + 4)));
        Assert.Equal(4u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(Primary(17) + 12)));

        var source = new Ps2WorldzoneNativeSource(new BufferedAssetSource(path, "z_sm_net.pak.ps2", bytes));
        var scene = source.Prepare(bytes, WorldzoneTimeOfDay.Day, 1, token: TestContext.Current.CancellationToken);
        var passes = scene.Draws.Where(static d => d.Id.MdlName == "0031D570" &&
            d.Id.LeafIndex is 2797 or 2537 or 1683 or 1716).ToArray();
        Assert.Collection(passes,
            static draw => Check(draw, 2797, 4, 0x34623305, 0x0A),
            static draw => Check(draw, 2537, 6, 0x34623305, 0x44),
            static draw => Check(draw, 1683, 8, 0x19399741, 0x54),
            static draw => Check(draw, 1716, 9, 0xE6BE2F91, 0x44));
        var positions = passes[0].Vertices.ToArray().Select(static vertex => vertex.Position).ToArray();
        var indices = passes[0].Indices.ToArray();
        Assert.Equal(8, positions.Length);
        Assert.Equal(12, indices.Length);
        foreach (var pass in passes)
        {
            Assert.Equal(positions, pass.Vertices.ToArray().Select(static vertex => vertex.Position));
            Assert.Equal(indices, pass.Indices.ToArray());
        }

        static void Check(Ps2WorldzonePreparedDraw draw, int leaf, uint slot, uint texture, ulong alpha)
        {
            Assert.Equal(leaf, draw.Id.LeafIndex);
            Assert.Equal(texture, draw.State.TextureChecksum);
            Assert.Equal(alpha, draw.State.Alpha);
            var group = Assert.IsType<ZoneTextureGroup>(draw.SubmissionGroup);
            Assert.EndsWith("::0004ACC0", group.Member, StringComparison.Ordinal);
            Assert.Equal(0f, group.Priority);
            Assert.Equal(slot, group.Slot);
        }
    }

    private static (uint TypeHash, ArchiveEntry Entry) Entry(uint type, long offset, uint key, uint parent = 0,
        bool companion = false) => (type, new ArchiveEntry
        {
            Offset = offset,
            Size = 16,
            PakTypeHash = type,
            PakAssetChecksum = key,
            PakParentChecksum = parent,
            InCompanion = companion
        });

    private static Ps2WorldzonePreparedDraw Draw(int ordinal, ZoneTextureGroup? group) =>
        new(new Ps2WorldzoneDrawId("mdl", ordinal, "world", 0), ordinal, 0, default, default, Matrix4x4.Identity,
            new Ps2GsRenderMetadata(null, null, null, null, null, null, null, null, null, null),
            default, null, 0, 0, default, null)
        { SubmissionGroup = group };
}
