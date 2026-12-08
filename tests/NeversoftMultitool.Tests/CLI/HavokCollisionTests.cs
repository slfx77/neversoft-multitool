// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Numerics;
using System.Text.Json.Nodes;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Collision;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.CLI;

public sealed class HavokCollisionTests(TestPaths paths)
{
    private const string Project8Ps3 = "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)";
    private const string Project8X360 = "Tony Hawk's Project 8 (2006-11-7, X360 - Final)";
    private const string ProvingGroundPs3 = "Tony Hawk's Proving Ground (2007-8-31, PS3 - Final)";
    private const string ProvingGroundX360 = "Tony Hawk's Proving Ground (2007-8-30, X360 - Final)";
    private const string Ps3Data = "PS3_GAME/USRDIR/DATA/";
    private const string X360Data = "DATA/COMPRESSED/";
    private const string BedroomDirectory = Ps3Data + "ZONES/z_bedroom.pak/";
    private static readonly int[] FirstBedroomTriangle = [0, 1, 2];
    private static readonly int[] AnimZoneFirstTriangles = [0, 1, 2, 2, 3, 0, 3, 2, 6];
    private static readonly int[] BellSourceTriangles = [0, 1, 2, 1, 3, 2, 4, 5, 6, 7, 4, 6];

    [CorpusFact]
    public async Task BedroomExportsTheNineAuthoredCollisionMeshes()
    {
        var input = Collision(Project8Ps3, BedroomDirectory + "z_bedroom_000226A0.hkc.ps3");
        var surfaces = Read(input);
        Assert.Equal(9, surfaces.Length);
        Assert.Equal(945, surfaces.Sum(surface => surface.Vertices.Length));
        Assert.Equal(1635, surfaces.Sum(surface => surface.Indices.Length / 3));
        Assert.Equal(FirstBedroomTriangle, surfaces[0].Indices[..3]);
        var minimum = surfaces[0].Vertices.Aggregate(Vector3.Min);
        Assert.InRange(Vector3.Distance(minimum, new Vector3(-16.68318f, 0.57813f, -6.56636f)), 0f, 0.00002f);

        var model = await Export(input);
        Assert.Equal(9, model.LogicalMeshes.Count);
        Assert.Equal(1635, CountTriangles(model));
    }

    [CorpusFact]
    public void BedroomPhantomsPreserveTheirBoxesAndChildRotation()
    {
        var input = Collision(Project8Ps3, BedroomDirectory + "z_bedroom_000366E0.hkc.ps3");
        var surfaces = Read(input);
        Assert.Equal(2, surfaces.Length);
        Assert.All(surfaces, surface =>
        {
            Assert.Equal(8, surface.Vertices.Length);
            Assert.Equal(36, surface.Indices.Length);
        });
        AssertNear(new Vector3(-7.198566f, 5.048287f, -10.940506f), surfaces[0].Vertices[6]);
        var vertices = surfaces.SelectMany(surface => surface.Vertices).ToArray();
        AssertNear(new Vector3(-21.576583f, -2.303799f, -43.921192f), vertices.Aggregate(Vector3.Min));
        AssertNear(new Vector3(-2.179784f, 8.249201f, -1.143291f), vertices.Aggregate(Vector3.Max));
    }

    [CorpusTheory]
    [InlineData(Project8Ps3, Ps3Data + "MISSIONS/m_bail_bonescenter.pak/B5541CD7.hkc.ps3")]
    [InlineData(Project8X360, X360Data + "MISSIONS/m_bail_bonescenter.pak/B5541CD7.hkc.xen")]
    public void MixedMissionKeepsBothTheRigidMeshAndThePhantom(string build, string member)
    {
        var surfaces = Read(Collision(build, member));
        Assert.Equal(2, surfaces.Length);
        Assert.Equal(12, surfaces.Sum(surface => surface.Vertices.Length));
        Assert.Equal(14, surfaces.Sum(surface => surface.Indices.Length / 3));
        var box = Assert.Single(surfaces, surface => surface.Vertices.Length == 8);
        AssertNear(new Vector3(118.254539f, 38.832222f, -51.280870f), box.Vertices[6]);
    }

    [CorpusFact]
    public void CityParkMoppListsKeepTheirTransformedPrimitivesAndNestedMeshes()
    {
        var input = Collision(Project8Ps3, Ps3Data + "ZONES/z_citypark.pak.ps3");
        using var archive = ArchiveFileSystem.TryOpen(input);
        Assert.NotNull(archive);
        var backend = ArchiveAssetBackend.TryBorrowLegacy(archive);
        Assert.NotNull(backend);
        var member = Assert.Single(backend.Entries, entry => entry.PakFullNameChecksum == 0x5EEFF7BF);
        Assert.Equal(0x8A20E0F8u, member.PakTypeHash);
        Assert.Equal(0xF8F44D9Bu, member.PakParentChecksum);

        var surfaces = HavokCollisionFile.Read(new ArchiveAssetSource(backend, member), TestContext.Current.CancellationToken);
        Assert.Equal(395, surfaces.Length);
        Assert.Equal(14_744, surfaces.Sum(surface => surface.Vertices.Length));
        Assert.Equal(23_415, surfaces.Sum(surface => surface.Indices.Length / 3));
        var cylinders = surfaces.Select(surface => surface.Cylinder).OfType<HavokCollisionCylinder>().ToArray();
        Assert.Equal(85, cylinders.Length);
        AssertNear(new Vector3(265.677612f, -0.39927936f, 118.864792f), cylinders[0].Start, 0.0001f);
        AssertNear(new Vector3(265.677612f, 4.60072035f, 118.864792f), cylinders[0].End, 0.0001f);
        Assert.Equal(0.117611788f, cylinders[0].Radius);
    }

    [CorpusTheory]
    [InlineData(Project8Ps3, Ps3Data, ".ps3", "z_cretepark", 0x9257FB42u, 0x344C4166u, 373)]
    [InlineData(Project8X360, X360Data, ".xen", "z_cretepark", 0x9257FB42u, 0x344C4166u, 373)]
    [InlineData(Project8Ps3, Ps3Data, ".ps3", "z_ghetto", 0x8037407Eu, 0x262CFA5Au, 1343)]
    [InlineData(Project8X360, X360Data, ".xen", "z_ghetto", 0x8037407Eu, 0x262CFA5Au, 1343)]
    public void Project8TranslatedSpheresKeepTheirAuthoredCentersAndRadii(string build, string data,
        string suffix, string zone, uint key, uint parent, int expectedSurfaces)
    {
        var input = Collision(build, data + $"ZONES/{zone}.pak{suffix}");
        using var archive = ArchiveFileSystem.TryOpen(input);
        Assert.NotNull(archive);
        var backend = ArchiveAssetBackend.TryBorrowLegacy(archive);
        Assert.NotNull(backend);
        var member = Assert.Single(backend.Entries, entry => entry.PakFullNameChecksum == key);
        Assert.Equal(0x8A20E0F8u, member.PakTypeHash);
        Assert.Equal(parent, member.PakParentChecksum);

        var surfaces = HavokCollisionFile.Read(new ArchiveAssetSource(backend, member), TestContext.Current.CancellationToken);
        Assert.Equal(expectedSurfaces, surfaces.Length);
        var spheres = surfaces.Where(static surface => surface.Sphere.HasValue).ToArray();
        HavokCollisionSphere[] expected = zone == "z_cretepark"
            ? [new(new Vector3(-179.3222351f, 30.87731934f, 12.82457447f), 6.949807167f)]
            : [new(new Vector3(190.7833862f, -1.929408431f, -133.5310516f), 0.9998832345f),
                new(new Vector3(198.9445496f, -1.697490335f, -141.5460510f), 0.7999065518f)];
        Assert.Equal(expected, spheres.Select(surface => Assert.IsType<HavokCollisionSphere>(surface.Sphere)));
        Assert.All(spheres, surface =>
        {
            var sphere = Assert.IsType<HavokCollisionSphere>(surface.Sphere);
            Assert.Equal(482, surface.Vertices.Length);
            Assert.Equal(960, surface.Indices.Length / 3);
            Assert.Equal(sphere.Center + Vector3.UnitY * sphere.Radius, surface.Vertices[0]);
            Assert.Equal(sphere.Center - Vector3.UnitY * sphere.Radius, surface.Vertices[^1]);
            var a = surface.Vertices[surface.Indices[0]];
            var b = surface.Vertices[surface.Indices[1]];
            var c = surface.Vertices[surface.Indices[2]];
            Assert.True(Vector3.Dot(Vector3.Cross(b - a, c - a), Vector3.UnitY) > 0);
        });
    }

    [CorpusFact]
    public async Task SchoolExteriorOverlayKeepsTheOwnedTransformedCapsule()
    {
        var input = Collision(Project8Ps3, Ps3Data + "ZONES/z_outschool.pak.ps3");
        var token = TestContext.Current.CancellationToken;
        var (source, _, inputs, _) = NamedParkRenderInput.Open(input, "School (Exterior)", token);
        await using var owner = inputs;
        var original = Assert.IsType<ArchiveAssetSource>(source);
        var member = Assert.Single(original.Backend.Entries, entry => entry.PakFullNameChecksum == 0x8B7373C4);
        Assert.Equal(0x8A20E0F8u, member.PakTypeHash);
        Assert.Equal(0x2D68C9E0u, member.PakParentChecksum);
        Assert.Equal(original.Entry.PakFullNameChecksum, member.PakParentChecksum);

        const float scale = 2f;
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "z_outschool",
            SourceKind = ModelSourceKind.XbxScene,
            IncludeCollisionOverlay = true,
            WorldzoneScale = scale,
            CancellationToken = token
        });
        var overlay = Assert.Single(document.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
        Assert.Equal(member.Name, overlay.CompanionName);
        Assert.Equal(392, overlay.ObjectCount);
        Assert.Equal(14_833, overlay.TriangleCount);
        var capsule = Assert.Single(overlay.HavokCapsules);
        AssertNear(new Vector3(-99.62612152f, 5.908820629f, -122.53629303f), capsule.Start);
        AssertNear(new Vector3(-99.62612152f, 11.35048103f, -122.53629303f), capsule.End);
        Assert.Equal(1.040130615234375f, capsule.Radius);

        var mesh = Assert.Single(document.Meshes, item => item.Name == CollisionGeometryWriter.OverlayName);
        var primitive = Assert.Single(mesh.Primitives);
        Assert.Equal(overlay.TriangleCount, primitive.TriangleCount);
        var top = (capsule.End + Vector3.UnitY * capsule.Radius) * scale;
        Assert.Contains(primitive.Vertices, vertex => Vector3.Distance(vertex.Position, top) <= 0.00002f);
        var metadata = NativeRenderMetadataJson.ToDictionary(overlay);
        Assert.Equal(scale, Assert.IsType<float>(metadata["havokCapsuleScale"]));
        var entry = Assert.Single(Assert.IsType<Dictionary<string, object?>[]>(metadata["havokCapsules"]));
        Assert.Equal(capsule.Radius, Assert.IsType<float>(entry["radius"]));
    }

    [CorpusTheory]
    [InlineData(ProvingGroundPs3, Ps3Data + "COMPRESSED/PS3/ZONES/Z_BELL.PAK/z_bell_001FCA00.hkc.ps3")]
    [InlineData(ProvingGroundX360, X360Data + "ZONES/z_bell.pak/z_bell_01474BC0.hkc.xen")]
    public void BellPhantomsUseTheProvingGroundLayout(string build, string member)
    {
        var surfaces = Read(Collision(build, member));
        Assert.Equal(12, surfaces.Length);
        Assert.Equal(144, surfaces.Sum(surface => surface.Indices.Length / 3));
        AssertNear(new Vector3(366.084506f, 2.011517f, 54.120505f), surfaces[3].Vertices[0], 0.00007f);
        AssertNear(new Vector3(371.237577f, 7.485473f, 39.244737f), surfaces[3].Vertices[6], 0.00007f);
    }

    [CorpusTheory]
    [InlineData(ProvingGroundPs3, Ps3Data + "COMPRESSED/PS3/ZONES/Z_ANIM.PAK/182893A6.hkc.ps3")]
    [InlineData(ProvingGroundX360, X360Data + "ZONES/z_anim.pak/182893A6.hkc.xen")]
    public void AnimZoneReadsTheExtendedMeshVertexAndIndexStrides(string build, string member)
    {
        var surface = Assert.Single(Read(Collision(build, member)));
        Assert.Equal(56, surface.Vertices.Length);
        Assert.Equal(90, surface.Indices.Length);
        Assert.Equal(AnimZoneFirstTriangles, surface.Indices[..9]);
        AssertNear(new Vector3(-74.291374f, 0f, -35.190243f), surface.Vertices.Aggregate(Vector3.Min));
        AssertNear(new Vector3(101.768364f, 0f, 53.346783f), surface.Vertices.Aggregate(Vector3.Max));
    }

    [CorpusTheory]
    [InlineData(ProvingGroundPs3, Ps3Data + "COMPRESSED/PS3/ZONES/Z_BELL.PAK/z_bell_0022ECA0.hkc.ps3")]
    [InlineData(ProvingGroundX360, X360Data + "ZONES/z_bell.pak/z_bell_014BC700.hkc.xen")]
    public void BellExtendedMeshKeepsItsTriangleAndPrimitiveSubparts(string build, string member)
    {
        var surfaces = Read(Collision(build, member));
        Assert.Equal(3, surfaces.Length);
        Assert.Equal(24, surfaces.Sum(surface => surface.Vertices.Length));
        Assert.Equal(28, surfaces.Sum(surface => surface.Indices.Length / 3));
        Assert.Equal(BellSourceTriangles, surfaces[0].Indices);
        AssertNear(new Vector3(1.174273f, 1.481399f, 0.011216f), surfaces[1].Vertices[6]);
        AssertNear(new Vector3(1.174273f, 1.443170f, 0.123376f), surfaces[2].Vertices[6]);
    }

    [CorpusTheory]
    [InlineData(ProvingGroundPs3, Ps3Data + "COMPRESSED/PS3/ZONES/Z_BELL.PAK/z_bell_00237940.hkc.ps3")]
    [InlineData(ProvingGroundX360, X360Data + "ZONES/z_bell.pak/z_bell_014D0980.hkc.xen")]
    public void BellCylinderKeepsTheOrientedEndpointsAndPreviewWinding(string build, string member)
    {
        var surface = Assert.Single(Read(Collision(build, member)));
        var cylinder = Assert.IsType<HavokCollisionCylinder>(surface.Cylinder);
        AssertNear(new Vector3(0.0007396191f, 0.010082269f, 0.0015518107f), cylinder.Start);
        AssertNear(new Vector3(0.0007396191f, 1.2262273f, 0.0015518832f), cylinder.End);
        AssertNear(new Vector3(0f, 5.963659e-8f, -1f), cylinder.RadialU);
        Assert.Equal(-Vector3.UnitX, cylinder.RadialV);
        Assert.Equal(0.3759999573f, cylinder.Radius);
        Assert.Equal(0f, cylinder.ConvexMargin);

        Assert.Equal(66, surface.Vertices.Length);
        Assert.Equal(128, surface.Indices.Length / 3);
        AssertNear(cylinder.Start + cylinder.Radius * cylinder.RadialU, surface.Vertices[0]);
        AssertNear(cylinder.End + cylinder.Radius * cylinder.RadialV, surface.Vertices[40]);
        var a = surface.Vertices[surface.Indices[0]];
        var b = surface.Vertices[surface.Indices[1]];
        var c = surface.Vertices[surface.Indices[2]];
        Assert.True(Vector3.Dot(Vector3.Cross(b - a, c - a), cylinder.RadialU) > 0);
    }

    [CorpusFact]
    public async Task PackedModelCompanionExportsBothBoxesFromItsOriginalArchive()
    {
        var input = Collision(Project8Ps3, Ps3Data + "ZONES/global.pak.ps3");
        _ = Collision(Project8Ps3, Ps3Data + "ZONES/global.pab.ps3");
        var model = await Export(input, "B5FB8774.mhkc.ps3/.");
        Assert.Equal(2, model.LogicalMeshes.Count);
        Assert.Equal(24, CountTriangles(model));
    }

    [CorpusFact]
    public async Task PackedCylinderCompanionExportsThePreviewAndSourceRadii()
    {
        var input = Collision(Project8Ps3, Ps3Data + "ZONES/global.pak.ps3");
        _ = Collision(Project8Ps3, Ps3Data + "ZONES/global.pab.ps3");
        var model = await Export(input, "CD950DC7.mhkc.ps3");
        Assert.Equal(3, model.LogicalMeshes.Count);
        Assert.Equal(268, CountTriangles(model));

        var cylinders = model.LogicalMeshes
            .Select(mesh => mesh.Extras?["neversoftHavokCylinder"])
            .OfType<JsonObject>()
            .OrderBy(cylinder => cylinder["radius"]!.GetValue<float>()).ToArray();
        Assert.Equal(2, cylinders.Length);
        Assert.Equal(0.345999956f, cylinders[0]["radius"]!.GetValue<float>());
        Assert.Equal(0.395999908f, cylinders[1]["radius"]!.GetValue<float>());
        Assert.All(cylinders, cylinder => Assert.Equal(0f, cylinder["convexMargin"]!.GetValue<float>()));
        Assert.InRange(cylinders[0]["end"]![1]!.GetValue<float>(), 0.95622f, 0.95624f);
        Assert.InRange(cylinders[1]["end"]![1]!.GetValue<float>(), 1.22495f, 1.22498f);
    }

    private static async Task<ModelRoot> Export(string input, string? entry = null)
    {
        const string prefix = "nmt-havok-collision-";
        var destination = Directory.CreateTempSubdirectory(prefix);
        try
        {
            string[] args = entry is null ? ["mesh", input] : ["mesh", input, "--entry", entry];
            var command = Program.BuildRootCommand().Parse([.. args, "--format", "glb", "-o", destination.FullName]);
            Assert.Empty(command.Errors);
            Assert.Equal(0, await command.InvokeAsync(new InvocationConfiguration(), TestContext.Current.CancellationToken));
            var output = Assert.Single(destination.GetFiles("*.glb"));
            return ModelRoot.Load(output.FullName);
        }
        finally
        {
            TestDirectoryCleanup.Delete(destination.FullName, Path.GetTempPath(), prefix);
        }
    }

    private static int CountTriangles(ModelRoot model) =>
        model.LogicalMeshes.SelectMany(mesh => mesh.Primitives).Sum(primitive => primitive.GetTriangleIndices().Count());

    private static HavokCollisionFile.Surface[] Read(string input) =>
        HavokCollisionFile.Read(File.ReadAllBytes(input), TestContext.Current.CancellationToken);

    private static void AssertNear(Vector3 expected, Vector3 actual, float tolerance = 0.00002f) =>
        Assert.InRange(Vector3.Distance(expected, actual), 0f, tolerance);

    private string Collision(string build, string member)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The console retail corpus is unavailable.");
        var path = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(build), member);
        Assert.SkipUnless(File.Exists(path), "The selected Havok collision fixture is unavailable.");
        return path;
    }
}
