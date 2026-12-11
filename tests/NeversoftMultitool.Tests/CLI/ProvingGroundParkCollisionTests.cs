// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ProvingGroundParkCollisionTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RetailSkateLoungePlacesItsOwnedCollisionInTheSharedScene(bool ps3)
    {
        var build = ps3 ? "2007-8-31, PS3" : "2007-8-30, X360";
        var install = Path.Combine(paths.SampleBuildsDir ?? "", $"Tony Hawk's Proving Ground ({build} - Final)");
        var package = ps3
            ? Path.Combine(install, "PS3_GAME", "USRDIR", "DATA", "ZONES", "Z_CRIB.PAK.PS3")
            : Path.Combine(install, "DATA", "COMPRESSED", "ZONES", "z_crib.pak.xen");
        Assert.SkipWhen(!File.Exists(package), "The retail Proving Ground Skate Lounge is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var (source, _, inputs, _) = NamedParkRenderInput.Open(install, "Your Skate Lounge", token);
        await using var owner = inputs;
        var archive = Assert.IsType<ArchiveAssetSource>(source);
        Assert.Equal(0x3F19314Au, archive.Entry.PakFullNameChecksum);
        var companion = Assert.Single(archive.Backend.Entries, entry => entry.PakFullNameChecksum == 0x99028B6E);
        Assert.Equal(archive.Entry.PakFullNameChecksum, companion.PakParentChecksum);
        Assert.True(CollisionOverlayResolver.HasSupportedCompanion(archive, archive.EntryName, ModelSourceKind.XbxScene, token));
        var auxiliaryEntry = Assert.Single(archive.Backend.Entries, entry => entry.PakFullNameChecksum == 0xD171AB7B);
        var auxiliary = new ArchiveAssetSource(archive.Backend, auxiliaryEntry);
        Assert.False(CollisionOverlayResolver.HasSupportedCompanion(auxiliary, auxiliary.EntryName, ModelSourceKind.XbxScene, token));

        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = archive,
            FileName = archive.EntryName,
            OutputStem = "z_crib",
            SourceKind = ModelSourceKind.XbxScene,
            IncludeCollisionOverlay = true,
            CancellationToken = token
        });
        var overlay = Assert.Single(document.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
        Assert.Equal(companion.Name, overlay.CompanionName);
        Assert.Equal(42, overlay.ObjectCount);
        Assert.Equal(546, overlay.TriangleCount);
        var geometry = Assert.Single(Assert.Single(document.Meshes, mesh => mesh.Name == "collision_overlay").Primitives);
        Assert.Equal(510, geometry.Vertices.Length);
        var positions = geometry.Vertices.Select(vertex => vertex.Position).ToArray();
        Assert.Equal(new Vector3(-0.15507245f, -2.604741f, -579.2352f), positions.Aggregate(Vector3.Min));
        Assert.Equal(new Vector3(431.3042f, 82.38867f, 3.3996277f), positions.Aggregate(Vector3.Max));

        var authoredVertices = document.Meshes.Where(mesh => mesh.Name != "collision_overlay")
            .SelectMany(mesh => mesh.Primitives).SelectMany(primitive => primitive.Vertices)
            .Select(vertex => vertex.Position).ToHashSet();
        Assert.Equal(20, positions.Count(authoredVertices.Contains));

        SharedDocument? shared;
        string? reason;
        var adapted = ps3
            ? ProvingGroundPs3ParkSceneAdapter.TryAdapt(document, archive.DisplayName, out shared, out reason, token)
            : ProvingGroundXenParkSceneAdapter.TryAdapt(document, archive.DisplayName, out shared, out reason, token);
        Assert.True(adapted, reason);
        Assert.NotNull(shared);
        var sharedOverlay = Assert.Single(shared.Meshes.SelectMany(mesh => mesh.Primitives),
            primitive => primitive.Name == "collision_overlay");
        Assert.Equal(546 * 3, sharedOverlay.Indices.Count);
    }
}
