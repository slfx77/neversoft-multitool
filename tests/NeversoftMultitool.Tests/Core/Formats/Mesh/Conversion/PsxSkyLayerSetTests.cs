// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Trg;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     The sky's layer set comes from the one node whose command list creates the backgrounds: the start RESTART node
///     the AUTOEXEC commands name, else the first registering node, named as not proven where the nodes disagree.
/// </summary>
public sealed class PsxSkyLayerSetTests
{
    private const uint Dome = 0x37FAF2CD;
    private const uint Skyline = 0x3B90D2FF;

    /// <summary>The proven start node's registrations win over an earlier node's, and their position anchors the sky.</summary>
    [Fact]
    public void TheProvenStartNodeGivesTheLayerSet()
    {
        var trigger = Trigger(
            Autoexec("start"),
            Restart("other", 1, Dome, Skyline),
            Restart("start", 2, Skyline, Dome));

        var ranks = PsxSkyDomeClassifier.CollectBackgroundRegistrations(trigger, out var anchor, out var notProven);

        Assert.Equal(new Dictionary<uint, int> { [Skyline] = 0, [Dome] = 1 }, ranks);
        Assert.Equal(2, anchor!.X);
        Assert.False(notProven);
    }

    /// <summary>Without a proven start, disagreeing nodes leave the first registering node's set, named as not proven.</summary>
    [Fact]
    public void DisagreeingNodesWithoutAStartAreNamed()
    {
        var trigger = Trigger(
            Restart("a", 1, Dome),
            Restart("b", 2, Dome, Skyline));

        var ranks = PsxSkyDomeClassifier.CollectBackgroundRegistrations(trigger, out var anchor, out var notProven);

        Assert.Equal(new Dictionary<uint, int> { [Dome] = 0 }, ranks);
        Assert.Equal(1, anchor!.X);
        Assert.True(notProven);
    }

    /// <summary>Nodes that repeat one sequence (l2a1 has three) agree, so the first stands in without a name.</summary>
    [Fact]
    public void RepeatedSequencesAgree()
    {
        var trigger = Trigger(
            Restart("a", 1, Dome, Skyline),
            Restart("b", 2, Dome, Skyline),
            Restart("c", 3, Dome, Skyline));

        var ranks = PsxSkyDomeClassifier.CollectBackgroundRegistrations(trigger, out _, out var notProven);

        Assert.Equal(new Dictionary<uint, int> { [Dome] = 0, [Skyline] = 1 }, ranks);
        Assert.False(notProven);
    }

    /// <summary>A co-located distant backdrop the static document claims is recorded as unregistered.</summary>
    [Fact]
    public void AClaimedBackdropIsUnregistered()
    {
        var bank = new PsxMeshFile
        {
            Version = 4,
            Objects = [new PsxMeshObject { MeshIndex = 0 }, new PsxMeshObject { MeshIndex = 1, Flags = 0x2000 }],
            Meshes = [Mesh(), Mesh()],
            MeshNameHashes = [Dome, 0x87654321],
            TextureHashes = [],
            ScaleDivisor = 1f,
            TranslationDivisor = 1f
        };
        var level = new PsxMeshFile
        {
            Version = 4, Objects = [], Meshes = [], MeshNameHashes = [], TextureHashes = [], ScaleDivisor = 1f,
            TranslationDivisor = 1f
        };

        var sky = Assert.IsType<PsxSkyDomeClassifier.Result>(
            PsxSkyDomeClassifier.Classify(level, bank, Trigger(Restart("a", 0, Dome))));

        Assert.Equal([0, 1], sky.ObjectIndices.Order());
        Assert.Equal([1], sky.UnregisteredObjectIndices);
        Assert.False(sky.StartNodeNotProven);
    }

    private static TrgFile Trigger(params TrgNode[] nodes) => new() { Nodes = [.. nodes] };

    private static TrgNode Autoexec(string start)
    {
        return new TrgNode
        {
            TypeId = TrgNodeMetadata.TypeAutoexec,
            Name = "autoexec",
            Commands = [new TrgCommand { Opcode = 0x8C, Args = [start] }]
        };
    }

    private static TrgNode Restart(string name, double x, params uint[] checksums)
    {
        return new TrgNode
        {
            TypeId = TrgNodeMetadata.TypeRestart,
            Name = name,
            Position = new TrgPosition { X = x },
            Commands = checksums.Select(static checksum => new TrgCommand
            {
                Opcode = 0xAB,
                Args = [$"0x{checksum:X8}"]
            }).ToList()
        };
    }

    private static PsxMesh Mesh() => new() { Vertices = [], Normals = [], Faces = [] };
}
