// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Tests.Core.Formats.Script;
using NeversoftMultitool.Tests.Helpers;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Thug2XbxPackedCompositionTests(TestPaths paths)
{
    private const string Xbox = "Tony Hawk's Underground 2 (2004-8-25, Xbox - Final)";
    private const string ScratchPrefix = "nmt-thug2-packed-composition-";

    [CorpusTheory]
    [InlineData("TR", false)]
    [InlineData("DJ", true)]
    public void PackedAndExtractedRoutesEmitIdenticalGeometryTexturesAndCollision(string stem, bool overlay)
    {
        var root = RetailRoot();
        var token = TestContext.Current.CancellationToken;
        var park = Assert.Single(Thug2XbxPackedParkCatalog.Read(root, token), entry => entry.LevelStem == stem);
        var physical = FileSystemAssetSource.FindRelativeFile(root,
            $"data/pre/{stem}scn/levels/{stem}/{stem}.scn.xbx");
        Assert.SkipWhen(physical is null, "Matching retained extracted scene unavailable.");
        var backend = ArchiveAssetBackend.TryOpen(park.ScenePackagePath);
        Assert.NotNull(backend);
        using var owner = backend.FileSystem;
        var main = Thug2XbxPackedParkCatalog.FindMain(park, backend, token);
        Assert.NotNull(main);
        var parser = new MeshModelParser();
        var packed = parser.Parse(Request(main, overlay));
        var extracted = parser.Parse(Request(new FileSystemAssetSource(physical), overlay));
        var packedIdentity = Assert.Single(packed.NativeMetadata.OfType<Thug2XbxLevelCompositionMetadata>());
        var looseIdentity = Assert.Single(extracted.NativeMetadata.OfType<Thug2XbxLevelCompositionMetadata>());
        Assert.Equal("xbox_prx", packedIdentity.SourceLayout);
        Assert.Equal("xbox_pre", looseIdentity.SourceLayout);
        Assert.Equal(looseIdentity.StructureName, packedIdentity.StructureName);
        Assert.Equal(looseIdentity.LevelSceneName, packedIdentity.LevelSceneName, ignoreCase: true);
        Assert.Equal(looseIdentity.SkySceneName, packedIdentity.SkySceneName, ignoreCase: true);
        Assert.False(packedIdentity.IsNetworkVariant);
        Assert.Contains(packed.Meshes, mesh => mesh.Name.StartsWith("level__", StringComparison.Ordinal));
        var skies = packed.Meshes.Where(mesh => mesh.Name.StartsWith("sky__", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(skies);
        Assert.All(skies.SelectMany(mesh => mesh.Primitives), primitive =>
            Assert.Single(primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>()));
        Assert.NotEmpty(packed.Textures);
        Assert.Equal(extracted.TriangleCount, packed.TriangleCount);
        if (overlay)
        {
            var actual = Assert.Single(packed.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
            Assert.Equal(Assert.Single(extracted.NativeMetadata.OfType<CollisionOverlayRenderMetadata>()), actual);
            Assert.True(actual.TriangleCount > 0);
        }
        else
        {
            Assert.Empty(packed.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
        }

        // Only source-layout provenance differs. The complete exported geometry, UVs, materials,
        // embedded textures and optional collision must remain identical across the two routes.
        packed.NativeMetadata.Remove(packedIdentity);
        extracted.NativeMetadata.Remove(looseIdentity);
        var exporter = new GltfModelExporter();
        var (packedGlb, packedTriangles) = exporter.BuildGlbBytes(packed);
        var (looseGlb, looseTriangles) = exporter.BuildGlbBytes(extracted);
        Assert.NotNull(packedGlb);
        Assert.NotNull(looseGlb);
        Assert.NotEmpty(packedGlb);
        Assert.Equal(looseTriangles, packedTriangles);
        Assert.Equal(looseGlb, packedGlb);
        Assert.NotEmpty(main.ReadBytes()); // Temporary collision retirement never closes the borrowed scene owner.
        if (!overlay)
        {
            Assert.False(CollisionOverlayResolver.TryPopulate(packed, main, main.EntryName,
                ModelSourceKind.XbxScene, cancellationToken: token));
            Assert.Equal(packedGlb, exporter.BuildGlbBytes(packed).GlbBytes);
        }
    }

    [CorpusTheory]
    [InlineData("valid", true)]
    [InlineData("missing", false)]
    [InlineData("duplicate", false)]
    [InlineData("malformed", false)]
    public void ExactCollisionPackageIsTerminalAndRetiredBeforePublication(string variant, bool expected)
    {
        var root = RetailRoot();
        var token = TestContext.Current.CancellationToken;
        var park = Assert.Single(Thug2XbxPackedParkCatalog.Read(root, token), entry => entry.LevelStem == "DJ");
        var scripts = Thug2XbxPackedParkCatalog.FindScriptPackage(root);
        Assert.NotNull(scripts);
        Assert.NotNull(park.CollisionPackagePath);
        var scriptMembers = ReadMembers(scripts, "scripts/game/Levels.qb", "scripts/game/menu/gamemenu_levelselect.qb");
        var sceneMembers = ReadMembers(park.ScenePackagePath, park.SceneMemberPath, park.SkyMemberPath,
            park.LevelTextureMemberPath, park.SkyTextureMemberPath);
        var collision = Assert.Single(ReadMembers(park.CollisionPackagePath, park.CollisionMemberPath));
        var temp = Directory.CreateTempSubdirectory(ScratchPrefix);
        try
        {
            var pre = temp.CreateSubdirectory("data/pre").FullName;
            File.WriteAllBytes(Path.Combine(pre, "qb_scripts.prx"), ScriptSourceScannerFixture.BuildPre(scriptMembers));
            var scenePath = Path.Combine(pre, "DJscn.prx");
            // A deliberately tempting valid same-name COL in the SCN package must never replace
            // a missing, ambiguous or malformed manifest-owned COL package.
            File.WriteAllBytes(scenePath, ScriptSourceScannerFixture.BuildPre([.. sceneMembers, collision]));
            var collisionPath = Path.Combine(pre, "DJcol.prx");
            if (variant != "missing")
            {
                (string Path, byte[] Data)[] members = variant switch
                {
                    "duplicate" => new[] { collision, collision },
                    "malformed" => [(collision.Path, new byte[] { 10, 0, 0, 0 })],
                    _ => [collision]
                };
                File.WriteAllBytes(collisionPath, ScriptSourceScannerFixture.BuildPre(members));
            }
            var localPark = Assert.Single(Thug2XbxPackedParkCatalog.Read(temp.FullName, token));
            var backend = ArchiveAssetBackend.TryOpen(scenePath);
            Assert.NotNull(backend);
            using (backend.FileSystem)
            {
                var main = Thug2XbxPackedParkCatalog.FindMain(localPark, backend, token);
                Assert.NotNull(main);
                Assert.True(Thug2XbxPackedParkCatalog.IsCanonicalSceneCandidate(main, token));
                Assert.Equal(expected, CollisionOverlayResolver.HasSupportedCompanion(main, main.EntryName,
                    ModelSourceKind.XbxScene, token));
                var document = new MeshModelParser().Parse(Request(main, true));
                Assert.Single(document.NativeMetadata.OfType<Thug2XbxLevelCompositionMetadata>());
                Assert.Equal(expected ? 1 : 0, document.NativeMetadata.OfType<CollisionOverlayRenderMetadata>().Count());
                Assert.NotEmpty(main.ReadBytes());
                if (File.Exists(collisionPath))
                {
                    using var exclusive = File.Open(collisionPath, FileMode.Open, FileAccess.Read, FileShare.None);
                    Assert.True(exclusive.Length > 0);
                }
            }
        }
        finally
        {
            TestDirectoryCleanup.Delete(temp.FullName, Path.GetTempPath(), ScratchPrefix);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExactTextureReadObservesCancellationWithoutCompanionFallback(bool cancelDuringRead)
    {
        using var stop = new CancellationTokenSource();
        var source = new ExactTextureSource(() => stop.Cancel());
        if (!cancelDuringRead) stop.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            MeshCompanionResolver.BuildXbxSceneTextureProvider(source, stop.Token));
        Assert.Equal(cancelDuringRead ? 1 : 0, source.Reads);
    }

    [Fact]
    public void InvalidExactTextureDoesNotSearchAnUnrelatedBank()
    {
        var source = new ExactTextureSource(static () => { });
        Assert.Null(MeshCompanionResolver.BuildXbxSceneTextureProvider(source, TestContext.Current.CancellationToken));
        Assert.Equal(1, source.Reads);
    }

    private string RetailRoot()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Xbox THUG2 original unavailable.");
        var root = Path.Combine(paths.SampleBuildsDir, paths.ResolveBuildName(Xbox));
        Assert.SkipWhen(Thug2XbxPackedParkCatalog.FindScriptPackage(root) is null, "Original Xbox PRX files unavailable.");
        return root;
    }

    private static MeshImportRequest Request(AssetSource source, bool collision) => new()
    {
        Source = source,
        FileName = source.EntryName,
        OutputStem = "park",
        SourceKind = ModelSourceKind.XbxScene,
        IncludeCollisionOverlay = collision,
        CancellationToken = TestContext.Current.CancellationToken
    };

    private static (string Path, byte[] Data)[] ReadMembers(string path, params string[] names)
    {
        var backend = ArchiveAssetBackend.TryOpen(path);
        Assert.NotNull(backend);
        using var owner = backend.FileSystem;
        return names.Select(name => (name, backend.ReadEntryBytes(Assert.Single(backend.Entries,
            entry => entry.FullName.Equals(name, StringComparison.OrdinalIgnoreCase))))).ToArray();
    }

    private sealed class ExactTextureSource(Action onRead) : AssetSource
    {
        public int Reads { get; private set; }
        public override string DisplayName => "owned.tex.xbx";
        public override string EntryName => DisplayName;
        public override byte[] ReadBytes() { Reads++; onRead(); return []; }
        public override bool CompanionExists(string nameWithExtension) => throw new InvalidOperationException("Unexpected companion search.");
        public override byte[]? TryReadCompanion(string nameWithExtension) => throw new InvalidOperationException("Unexpected companion search.");
        public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
            IReadOnlyList<string>? subdirs = null) => throw new InvalidOperationException("Unexpected companion search.");
    }
}
