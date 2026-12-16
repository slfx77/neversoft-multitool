using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Collision;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Public resolver/parser contracts for manifest-owned collision PREs. Editor
///     dictionaries remain dictionaries: these tests do not infer placed park objects.
///     Real Blender/browser execution belongs to the separate end-to-end smoke gate.
/// </summary>
public sealed class Thps4Ps2CollisionOverlayTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater 4 (2002-9-30, PS2 - Final)";
    private const string SceneSuffix = ".geom.ps2";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [CorpusFact]
    public void Corpus_AllThirteenMainsResolveExactlyFifteenOwnedComponents()
    {
        var root = FindSkate4Root();
        Assert.SkipWhen(root == null, "THPS4 PS2 canonical SKATE4 tree is not available");
        var scenes = Directory.EnumerateFiles(Path.Combine(root, "Levels"), "*", SearchOption.AllDirectories)
            .Where(static path => path.EndsWith(SceneSuffix, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal(29, scenes.Length);

        var accepted = 0;
        var componentCount = 0;
        var dictionaries = 0;
        long objects = 0, vertices = 0, faces = 0;
        var owners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in scenes)
        {
            var source = new FileSystemAssetSource(path);
            var readable = CollisionOverlayResolver.TryReadThps4Ps2Collision(
                source, source.EntryName, Token, out var resolved, out var components);
            Assert.Equal(readable, CollisionOverlayResolver.HasSupportedCompanion(
                source, source.EntryName, ModelSourceKind.Ps2Geom, cancellationToken: Token));
            if (!readable)
            {
                Assert.Null(resolved);
                Assert.Null(components);
                continue;
            }

            accepted++;
            Assert.NotNull(resolved);
            Assert.NotNull(components);
            var composition = resolved.Composition;
            Assert.Equal(path, composition.LevelScenePath, true);
            Assert.Equal(composition.OuterShellScenePath == null ? 1 : 2, components.Count);
            AssertComponent(components[0], composition.ManifestEntry.LevelName, resolved.MainPackagePath,
                composition.OuterShellScenePath != null);
            if (components.Count == 2)
            {
                Assert.NotNull(composition.ManifestEntry.OuterShellName);
                Assert.NotNull(resolved.OuterShellPackagePath);
                AssertComponent(components[1], composition.ManifestEntry.OuterShellName!,
                    resolved.OuterShellPackagePath!, false);
            }

            foreach (var component in components)
            {
                Assert.True(owners.Add(component.OwnerName), component.OwnerName);
                Assert.Equal(8, component.Scene.Version);
                Assert.NotEmpty(component.Scene.Objects);
                componentCount++;
                if (component.IsDictionary)
                {
                    dictionaries++;
                }

                objects += component.Scene.Objects.Length;
                vertices += component.Scene.Objects.Sum(static obj => (long)obj.Vertices.Length);
                faces += component.Scene.Objects.Sum(static obj => (long)obj.Faces.Length);
            }
        }

        Assert.Equal(13, accepted);
        Assert.Equal(15, componentCount);
        Assert.Equal(2, dictionaries);
        Assert.Equal(10_766, objects);
        Assert.Equal(538_221, vertices);
        Assert.Equal(486_113, faces); // Authored faces, not an emitted-triangle oracle.
    }

    [CorpusTheory]
    [InlineData("motox", 1)]
    [InlineData("sk4ed", 2)]
    [InlineData("sk4ed2", 2)]
    public void Parser_OrdinaryAndEditorOverlaysAreOptInOrderedAndExportable(string owner, int componentCount)
    {
        var path = FindLevelScene(owner);
        Assert.SkipWhen(path == null, $"THPS4 PS2 {owner} GEOM is not available");
        var source = new FileSystemAssetSource(path);
        Assert.True(CollisionOverlayResolver.TryReadThps4Ps2Collision(
            source, source.EntryName, Token, out var resolved, out var components));
        Assert.NotNull(resolved);
        Assert.NotNull(components);
        Assert.Equal(componentCount, components.Count);

        var parser = new MeshModelParser();
        var defaults = Parse(parser, path);
        var explicitOff = Parse(parser, path, false);
        Assert.Empty(defaults.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
        Assert.Empty(defaults.NativeMetadata.OfType<Thps4Ps2CollisionOverlayMetadata>());
        var (defaultGlb, defaultTriangles) = ModelExportService.BuildGlbBytes(defaults);
        var (offGlb, offTriangles) = ModelExportService.BuildGlbBytes(explicitOff);
        Assert.NotNull(defaultGlb);
        Assert.Equal(defaultTriangles, offTriangles);
        Assert.Equal(defaultGlb, offGlb);
        AssertGlbProvenance(defaultGlb, []);
        if (owner == "motox")
        {
            Assert.Equal(32_556, defaults.TriangleCount);
        }

        var overlaid = Parse(parser, path, true);
        Assert.Equal(Assert.Single(defaults.NativeMetadata.OfType<Thps4Ps2LevelCompositionMetadata>()),
            Assert.Single(overlaid.NativeMetadata.OfType<Thps4Ps2LevelCompositionMetadata>()));
        var overlays = overlaid.NativeMetadata.OfType<CollisionOverlayRenderMetadata>().ToArray();
        var bindings = overlaid.NativeMetadata.OfType<Thps4Ps2CollisionOverlayMetadata>().ToArray();
        Assert.Equal(componentCount, overlays.Length);
        Assert.Equal(componentCount, bindings.Length);
        Assert.Equal(defaults.TriangleCount + overlays.Sum(static overlay => overlay.TriangleCount),
            overlaid.TriangleCount);
        Assert.Equal(defaults.Meshes.Count + componentCount, overlaid.Meshes.Count);
        Assert.Equal(defaults.Materials.Count + componentCount, overlaid.Materials.Count);
        Assert.Equal(defaults.Textures.Count, overlaid.Textures.Count);
        Assert.Equal(defaults.Meshes.Select(static mesh => mesh.Name),
            overlaid.Meshes.Take(defaults.Meshes.Count).Select(static mesh => mesh.Name));
        Assert.Equal(defaults.Materials.Select(static material => material.Name),
            overlaid.Materials.Take(defaults.Materials.Count).Select(static material => material.Name));

        for (var index = 0; index < componentCount; index++)
        {
            var component = components[index];
            var overlay = overlays[index];
            var binding = bindings[index];
            // The level's nodes place and hide parts of its own scene, not of the shell around it.
            var shown = index == 0 ? LevelParts.Place(component.Scene, source, defaults, Token) : component.Scene;
            Assert.Equal(component.CompanionName, overlay.CompanionName);
            Assert.Equal(shown.Objects.Length, overlay.ObjectCount);
            Assert.Equal(resolved.Composition.ManifestEntry.StructureName, binding.StructureName);
            Assert.Equal(component.OwnerName, binding.OwnerName);
            Assert.Equal(component.CompanionName, binding.CompanionName);
            Assert.Equal(component.IsDictionary, binding.IsDictionary);
            Assert.Equal(component.MatchedRenderObjects, binding.MatchedRenderObjects);
            Assert.InRange(binding.MatchedRenderObjects, 1, component.Scene.Objects.Length);
            if (component.IsDictionary)
            {
                Assert.Equal(215, binding.MatchedRenderObjects);
            }

            if (component.OwnerName.Equals("sk4ed_shell", StringComparison.OrdinalIgnoreCase))
            {
                Assert.Equal(241, binding.MatchedRenderObjects);
            }

            if (component.OwnerName.Equals("sk4ed2_shell", StringComparison.OrdinalIgnoreCase))
            {
                Assert.Equal(340, binding.MatchedRenderObjects);
            }

            var standalone = CollisionDocument(shown);
            Assert.Equal(standalone.TriangleCount, overlay.TriangleCount);
            var expected = Assert.Single(Assert.Single(standalone.Meshes).Primitives);
            var actual = Assert.Single(overlaid.Meshes[defaults.Meshes.Count + index].Primitives);
            Assert.Equal(expected.Vertices.Select(static vertex => vertex.Position),
                actual.Vertices.Select(static vertex => vertex.Position));
            Assert.Equal(expected.Indices, actual.Indices);
            Assert.Empty(actual.NativeMetadata.OfType<PsxSkyRenderMetadata>());
            var material = overlaid.Materials[actual.MaterialIndex];
            Assert.Equal(ModelAlphaMode.Blend, material.AlphaMode);
            Assert.True(material.DoubleSided);
            Assert.True(material.Unlit);
        }

        var (glb, triangles) = ModelExportService.BuildGlbBytes(overlaid);
        Assert.NotNull(glb);
        Assert.Equal(overlaid.TriangleCount, triangles);
        Assert.Equal("glTF"u8.ToArray(), glb.AsSpan(0, 4).ToArray());
        AssertGlbProvenance(glb, bindings);
        var blend = BlendPackageManifest.FromDocument(overlaid, owner + ".blend");
        var blendBindings = blend.NativeMetadata.Where(static item =>
            Equals(item["kind"], "thps4_ps2_collision_overlay")).ToArray();
        Assert.Equal(componentCount, blendBindings.Length);
        Assert.Equal(componentCount, blend.NativeMetadata.Count(static item =>
            Equals(item["kind"], "collision-overlay")));
        for (var index = 0; index < componentCount; index++)
        {
            Assert.Equal(bindings[index].OwnerName, blendBindings[index]["ownerName"]);
            Assert.Equal(bindings[index].CompanionName, blendBindings[index]["companionName"]);
            Assert.Equal(bindings[index].IsDictionary, blendBindings[index]["isDictionary"]);
            Assert.Equal(bindings[index].MatchedRenderObjects, blendBindings[index]["matchedRenderObjects"]);
        }
    }

    [CorpusFact]
    public void Populate_RequiresExactlyMatchingCompositionAndIsIdempotent()
    {
        var path = FindLevelScene("motox");
        Assert.SkipWhen(path == null, "THPS4 PS2 Motox GEOM is not available");
        var document = Parse(new MeshModelParser(), path);
        var identity = Assert.Single(document.NativeMetadata.OfType<Thps4Ps2LevelCompositionMetadata>());
        var originalMetadata = document.NativeMetadata.ToArray();
        var replacements = new[]
        {
            null,
            identity with { StructureName = "Level_NotMotox" },
            identity with { LevelSceneName = "other.geom.ps2" },
            identity with { SkySceneName = null },
            identity with { SkySceneName = "other_Sky.geom.ps2" },
            identity with { OuterShellSceneName = "other_shell.geom.ps2" }
        };
        foreach (var replacement in replacements)
        {
            document.NativeMetadata.RemoveAll(static metadata => metadata is Thps4Ps2LevelCompositionMetadata);
            if (replacement != null)
            {
                document.NativeMetadata.Add(replacement);
            }

            AssertRejectedWithoutMutation(document, path);
        }

        RestoreMetadata();
        document.NativeMetadata.Add(identity with { });
        AssertRejectedWithoutMutation(document, path);
        RestoreMetadata();

        AssertRejectedWithoutMutation(CopyDocument(document, ModelSourceKind.Generic, document.NativeSource), path);
        AssertRejectedWithoutMutation(CopyDocument(document, ModelSourceKind.Ps2Geom, null), path);
        var native = Assert.IsType<Ps2GeomNativeSource>(document.NativeSource);
        AssertRejectedWithoutMutation(CopyDocument(document, ModelSourceKind.Ps2Geom,
            native with { Scene = new Ps2GeomScene { Leaves = [] } }), path);
        var source = new FileSystemAssetSource(path);
        var state = DocumentState.Capture(document);
        Assert.False(CollisionOverlayResolver.TryPopulate(document, source, "other.geom.ps2",
            ModelSourceKind.Ps2Geom, cancellationToken: Token));
        state.AssertUnchanged(document);

        Assert.True(CollisionOverlayResolver.TryPopulate(document, source, source.EntryName,
            ModelSourceKind.Ps2Geom, cancellationToken: Token));
        Assert.Single(document.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
        AssertRejectedWithoutMutation(document, path);

        void RestoreMetadata()
        {
            document.NativeMetadata.Clear();
            document.NativeMetadata.AddRange(originalMetadata);
        }
    }

    [CorpusTheory]
    [InlineData("missing-package")]
    [InlineData("wrong-package-owner")]
    [InlineData("missing-entry")]
    [InlineData("duplicate-entry")]
    [InlineData("wrong-pre-version")]
    [InlineData("truncated-package")]
    [InlineData("wrong-collision-version")]
    [InlineData("malformed-collision")]
    [InlineData("missing-manifest")]
    [InlineData("malformed-manifest")]
    [InlineData("duplicate-manifest-owner")]
    [InlineData("missing-loader")]
    [InlineData("duplicate-loader")]
    [InlineData("modified-loader")]
    [InlineData("split-ordinary-loader")]
    [InlineData("owner-to-array")]
    [InlineData("owner-removed-level-colpre")]
    [InlineData("owner-unnamed-nested")]
    [InlineData("owner-scalar-alias")]
    [InlineData("owner-scalar-eol-alias")]
    [InlineData("owner-scalar-numbered-eol-alias")]
    [InlineData("owner-script-alias")]
    [InlineData("missing-sky")]
    public void PublicResolution_RejectsDamagedOwnershipTransactionally(string defect)
    {
        using var fixture = CopyFixture("motox");
        var source = new FileSystemAssetSource(fixture.MainPath);
        Assert.True(CollisionOverlayResolver.HasSupportedCompanion(
            source, source.EntryName, ModelSourceKind.Ps2Geom, cancellationToken: Token));
        var document = Parse(new MeshModelParser(), fixture.MainPath);
        var package = File.ReadAllBytes(fixture.MainPackagePath);
        var entryName = "Levels/motox/motox.col.ps2";
        var collision = Thps4Ps2CollisionPackage.Read(package, entryName, Token);
        // Even a valid same-stem loose COL must not rescue a damaged canonical owner.
        WriteFile(fixture.MainPath[..^SceneSuffix.Length] + ".col.ps2", collision);
        switch (defect)
        {
            case "missing-package":
                File.Delete(fixture.MainPackagePath);
                break;
            case "wrong-package-owner":
                WriteFile(fixture.MainPackagePath, BuildLiteralPre(("Levels/other/other.col.ps2", collision)));
                break;
            case "missing-entry":
                WriteFile(fixture.MainPackagePath, BuildLiteralPre());
                break;
            case "duplicate-entry":
                WriteFile(fixture.MainPackagePath, BuildLiteralPre((entryName, collision), (entryName, collision)));
                break;
            case "wrong-pre-version":
                BinaryPrimitives.WriteUInt32LittleEndian(package.AsSpan(4), 0xABCD0003);
                WriteFile(fixture.MainPackagePath, package);
                break;
            case "truncated-package":
                package = package[..^8];
                BinaryPrimitives.WriteInt32LittleEndian(package, package.Length);
                WriteFile(fixture.MainPackagePath, package);
                break;
            case "wrong-collision-version":
                BinaryPrimitives.WriteInt32LittleEndian(collision, 9);
                WriteFile(fixture.MainPackagePath, BuildLiteralPre((entryName, collision)));
                break;
            case "malformed-collision":
                WriteFile(fixture.MainPackagePath, BuildLiteralPre((entryName, [8, 0, 0, 0])));
                break;
            case "missing-manifest":
                File.Delete(fixture.ManifestPath);
                break;
            case "malformed-manifest":
                WriteFile(fixture.ManifestPath, [0xFF]);
                break;
            case "duplicate-manifest-owner":
            case "missing-loader":
            case "duplicate-loader":
            case "modified-loader":
            case "split-ordinary-loader":
            case "owner-to-array":
            case "owner-removed-level-colpre":
            case "owner-unnamed-nested":
            case "owner-scalar-alias":
            case "owner-scalar-eol-alias":
            case "owner-scalar-numbered-eol-alias":
            case "owner-script-alias":
                WriteFile(fixture.ManifestPath, MutateManifest(File.ReadAllBytes(fixture.ManifestPath), defect));
                break;
            case "missing-sky":
                Assert.NotNull(fixture.SkyPath);
                File.Delete(fixture.SkyPath!);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(defect));
        }

        Assert.False(CollisionOverlayResolver.TryReadThps4Ps2Collision(
            source, source.EntryName, Token, out var composition, out var components));
        Assert.Null(composition);
        Assert.Null(components);
        Assert.False(CollisionOverlayResolver.HasSupportedCompanion(
            source, source.EntryName, ModelSourceKind.Ps2Geom, cancellationToken: Token));
        AssertRejectedWithoutMutation(document, fixture.MainPath);
    }

    [CorpusTheory]
    [InlineData("sk4ed")]
    [InlineData("sk4ed2")]
    public void Editor_MainAndShellAreRequiredAtomicallyAndShellIdentityIsExact(string owner)
    {
        using var fixture = CopyFixture(owner);
        Assert.NotNull(fixture.ShellPackagePath);
        var source = new FileSystemAssetSource(fixture.MainPath);
        Assert.True(CollisionOverlayResolver.TryReadThps4Ps2Collision(
            source, source.EntryName, Token, out _, out var complete));
        Assert.Equal(2, complete!.Count);
        var document = Parse(new MeshModelParser(), fixture.MainPath);
        var identity = Assert.Single(document.NativeMetadata.OfType<Thps4Ps2LevelCompositionMetadata>());
        document.NativeMetadata.Remove(identity);
        document.NativeMetadata.Add(identity with { OuterShellSceneName = null });
        AssertRejectedWithoutMutation(document, fixture.MainPath);
        document.NativeMetadata.RemoveAll(static metadata => metadata is Thps4Ps2LevelCompositionMetadata);
        document.NativeMetadata.Add(identity);

        foreach (var packagePath in new[] { fixture.MainPackagePath, fixture.ShellPackagePath! })
        {
            var original = File.ReadAllBytes(packagePath);
            try
            {
                File.Delete(packagePath);
                AssertWholeOverlayRejected();
                WriteFile(packagePath, [0x00, 0x01, 0x02]);
                AssertWholeOverlayRejected();
            }
            finally
            {
                WriteFile(packagePath, original);
            }
        }

        Assert.True(CollisionOverlayResolver.HasSupportedCompanion(
            source, source.EntryName, ModelSourceKind.Ps2Geom, cancellationToken: Token));

        void AssertWholeOverlayRejected()
        {
            Assert.False(CollisionOverlayResolver.TryReadThps4Ps2Collision(
                source, source.EntryName, Token, out var composition, out var components));
            Assert.Null(composition);
            Assert.Null(components);
            Assert.False(CollisionOverlayResolver.HasSupportedCompanion(
                source, source.EntryName, ModelSourceKind.Ps2Geom, cancellationToken: Token));
            AssertRejectedWithoutMutation(document, fixture.MainPath);
        }
    }

    [CorpusFact]
    public void Parser_RejectedOverlayLeavesDefaultOffGlbByteIdentical()
    {
        using var fixture = CopyFixture("motox");
        File.Delete(fixture.MainPackagePath);
        var parser = new MeshModelParser();
        var plain = Parse(parser, fixture.MainPath);
        var optedIn = Parse(parser, fixture.MainPath, true);
        Assert.Single(optedIn.NativeMetadata.OfType<Thps4Ps2LevelCompositionMetadata>());
        Assert.Empty(optedIn.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
        Assert.Empty(optedIn.NativeMetadata.OfType<Thps4Ps2CollisionOverlayMetadata>());
        var (plainGlb, plainTriangles) = ModelExportService.BuildGlbBytes(plain);
        var (optedInGlb, optedInTriangles) = ModelExportService.BuildGlbBytes(optedIn);
        Assert.NotNull(plainGlb);
        Assert.Equal(plainTriangles, optedInTriangles);
        Assert.Equal(plainGlb, optedInGlb);
    }

    [CorpusTheory]
    [InlineData("motox")]
    [InlineData("Hof_Sky")]
    [InlineData("sk4ed_shell")]
    [InlineData("Can_Sky")]
    public void CanonicalNamespaceIsTerminalButCustomExactStemPairsKeepGenericBehavior(string owner)
    {
        var scene = FindLevelScene(owner);
        Assert.SkipWhen(scene == null, $"THPS4 PS2 {owner} scene is not available");
        using var fixture = CopyFixture("motox");
        var collision = Thps4Ps2CollisionPackage.Read(File.ReadAllBytes(fixture.MainPackagePath),
            "Levels/motox/motox.col.ps2", Token);
        using var directory = new TempDirectory();
        var canonical = Path.Combine(directory.Path, "SKATE4", "Levels", owner, owner + SceneSuffix);
        CopyFile(scene, canonical);
        WriteFile(canonical[..^SceneSuffix.Length] + ".col.ps2", collision);
        var source = new FileSystemAssetSource(canonical);
        Assert.False(CollisionOverlayResolver.HasSupportedCompanion(
            source, source.EntryName, ModelSourceKind.Ps2Geom, cancellationToken: Token));
        Assert.False(CollisionOverlayResolver.TryReadThps4Ps2Collision(
            source, source.EntryName, Token, out _, out _));

        var custom = Path.Combine(directory.Path, "custom", owner + SceneSuffix);
        CopyFile(scene, custom);
        WriteFile(custom[..^SceneSuffix.Length] + ".col.ps2", collision);
        var customSource = new FileSystemAssetSource(custom);
        Assert.True(CollisionOverlayResolver.HasSupportedCompanion(
            customSource, customSource.EntryName, ModelSourceKind.Ps2Geom, cancellationToken: Token));
        var customDocument = new ModelDocument { Name = owner, SourceKind = ModelSourceKind.Ps2Geom };
        Assert.True(CollisionOverlayResolver.TryPopulate(customDocument, customSource,
            customSource.EntryName, ModelSourceKind.Ps2Geom, cancellationToken: Token));
        Assert.Single(customDocument.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
        Assert.Empty(customDocument.NativeMetadata.OfType<Thps4Ps2CollisionOverlayMetadata>());
    }

    [Fact]
    public void CanonicalSkate4WadCannotAcquireGenericOverlayButCustomArchiveCan()
    {
        using var directory = new TempDirectory();
        var collision = CreateTriangleCol();
        Assert.Equal(8, ColFile.Parse(collision).Version);
        foreach (var (archiveName, accepted) in new[] { ("SKATE4", false), ("CUSTOM", true) })
        {
            var wadPath = WriteWad(directory.Path, archiveName,
                ("Levels/a/a.geom.ps2", [1]),
                ("Levels/a/a.col.ps2", collision));
            ArchiveAssetBackend? backend = null;
            try
            {
                backend = ArchiveAssetBackend.TryOpen(wadPath);
                Assert.NotNull(backend);
                var entry = backend.FindByPath("Levels/a/a.geom.ps2");
                Assert.NotNull(entry);
                var source = new ArchiveAssetSource(backend, entry);
                Assert.Equal(accepted, CollisionOverlayResolver.HasSupportedCompanion(
                    source, source.EntryName, ModelSourceKind.Ps2Geom, cancellationToken: Token));
                var document = new ModelDocument { Name = "a", SourceKind = ModelSourceKind.Ps2Geom };
                var state = DocumentState.Capture(document);
                Assert.Equal(accepted, CollisionOverlayResolver.TryPopulate(
                    document, source, source.EntryName, ModelSourceKind.Ps2Geom, cancellationToken: Token));
                if (accepted)
                {
                    Assert.Equal(1, document.TriangleCount);
                    Assert.Single(document.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
                    Assert.Empty(document.NativeMetadata.OfType<Thps4Ps2CollisionOverlayMetadata>());
                }
                else
                {
                    state.AssertUnchanged(document);
                }
            }
            finally
            {
                backend?.FileSystem.Dispose();
            }
        }
    }

    [Fact]
    public void AlreadyCancelledPublicRoutesThrowBeforeReadingOrMutating()
    {
        using var directory = new TempDirectory();
        var path = Path.Combine(directory.Path, "SKATE4", "Levels", "motox", "motox.geom.ps2");
        var source = new FileSystemAssetSource(path);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var document = new ModelDocument { Name = "cancelled", SourceKind = ModelSourceKind.Ps2Geom };
        var state = DocumentState.Capture(document);
        Assert.Throws<OperationCanceledException>(() => CollisionOverlayResolver.HasSupportedCompanion(
            source, source.EntryName, ModelSourceKind.Ps2Geom, cancellationToken: cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => CollisionOverlayResolver.TryReadThps4Ps2Collision(
            source, source.EntryName, cancellation.Token, out _, out _));
        Assert.Throws<OperationCanceledException>(() => CollisionOverlayResolver.TryPopulate(
            document, source, source.EntryName, ModelSourceKind.Ps2Geom, cancellationToken: cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "motox",
            SourceKind = ModelSourceKind.Ps2Geom,
            IncludeCollisionOverlay = true,
            CancellationToken = cancellation.Token
        }));
        state.AssertUnchanged(document);
        Assert.Empty(Directory.GetFileSystemEntries(directory.Path));
    }

    [Fact]
    public void DictionaryMetadataRemainsExplicitInTheBlenderManifest()
    {
        var metadata = new Thps4Ps2CollisionOverlayMetadata("Level_Sk4Ed", "sk4ed",
            "Sk4EdCol.pre::Levels/sk4ed/sk4ed.col.ps2", true, 215);
        var serialized = NativeRenderMetadataJson.ToDictionary(metadata);
        Assert.Equal("thps4_ps2_collision_overlay", serialized["kind"]);
        Assert.Equal(metadata.StructureName, serialized["structureName"]);
        Assert.Equal(metadata.OwnerName, serialized["ownerName"]);
        Assert.Equal(metadata.CompanionName, serialized["companionName"]);
        Assert.True(Assert.IsType<bool>(serialized["isDictionary"]));
        Assert.Equal(215, serialized["matchedRenderObjects"]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(33)]
    public void NegativeFixtureEncoderProducesAnExactValidLiteralOnlyPre(int size)
    {
        const string entry = "Levels/motox/motox.col.ps2";
        var original = Enumerable.Range(0, size).Select(static value => (byte)value).ToArray();
        Assert.Equal(original, Thps4Ps2CollisionPackage.Read(BuildLiteralPre((entry, original)), entry, Token));
    }

    private static void AssertComponent(Thps4Ps2CollisionComponent component, string owner,
        string package, bool isDictionary)
    {
        Assert.Equal(owner, component.OwnerName, true);
        Assert.Equal($"{Path.GetFileName(package)}::Levels/{owner}/{owner}.col.ps2", component.CompanionName,
            true);
        Assert.Equal(isDictionary, component.IsDictionary);
    }

    private static ModelDocument CollisionDocument(ColScene scene)
    {
        var document = new ModelDocument { Name = "collision-reference", SourceKind = ModelSourceKind.Collision };
        CollisionGeometryWriter.PopulateCollision(document, scene, true, cancellationToken: Token);
        return document;
    }

    private static ModelDocument Parse(MeshModelParser parser, string path, bool? includeOverlay = null)
    {
        var source = new FileSystemAssetSource(path);
        // Keep the omitted/default option genuinely omitted in its request.
        return parser.Parse(includeOverlay.HasValue
            ? new MeshImportRequest
            {
                Source = source,
                FileName = source.EntryName,
                OutputStem = Path.GetFileName(path)[..^SceneSuffix.Length],
                SourceKind = ModelSourceKind.Ps2Geom,
                IncludeCollisionOverlay = includeOverlay.Value,
                CancellationToken = Token
            }
            : new MeshImportRequest
            {
                Source = source,
                FileName = source.EntryName,
                OutputStem = Path.GetFileName(path)[..^SceneSuffix.Length],
                SourceKind = ModelSourceKind.Ps2Geom,
                CancellationToken = Token
            });
    }

    private static void AssertRejectedWithoutMutation(ModelDocument document, string path)
    {
        var source = new FileSystemAssetSource(path);
        var state = DocumentState.Capture(document);
        Assert.False(CollisionOverlayResolver.TryPopulate(
            document, source, source.EntryName, ModelSourceKind.Ps2Geom, cancellationToken: Token));
        state.AssertUnchanged(document);
    }

    private static ModelDocument CopyDocument(ModelDocument original, ModelSourceKind kind, ModelNativeSource? native)
    {
        var copy = new ModelDocument
        {
            Name = original.Name,
            SourceKind = kind,
            NativeSource = native,
            TriangleCount = original.TriangleCount
        };
        copy.Meshes.AddRange(original.Meshes);
        copy.Nodes.AddRange(original.Nodes);
        copy.Scenes.AddRange(original.Scenes);
        copy.Materials.AddRange(original.Materials);
        copy.Textures.AddRange(original.Textures);
        copy.NativeMetadata.AddRange(original.NativeMetadata);
        return copy;
    }

    private string? FindSkate4Root()
    {
        var manifests = paths.FindSampleFiles(Build, "Levels.qb").Where(static path =>
                path.Replace('\\', '/').EndsWith("/SKATE4/Scripts/Levels.qb", StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray();
        return manifests.Length == 1
            ? Directory.GetParent(Path.GetDirectoryName(manifests[0])!)!.FullName
            : null;
    }

    private string? FindLevelScene(string owner)
    {
        var matches = paths.FindSampleFiles(Build, owner + SceneSuffix).Where(path =>
            path.Replace('\\', '/').EndsWith($"/SKATE4/Levels/{owner}/{owner}{SceneSuffix}",
                StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private CopiedFixture CopyFixture(string owner)
    {
        var path = FindLevelScene(owner);
        Assert.SkipWhen(path == null, $"THPS4 PS2 {owner} canonical fixture is not available");
        Assert.True(Thps4Ps2LevelManifest.TryResolveCollision(path, out var resolved, Token));
        Assert.NotNull(resolved);
        return new CopiedFixture(resolved);
    }

    private static byte[] BuildLiteralPre(params (string Name, byte[] Data)[] entries)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, true);
        writer.Write(0);
        writer.Write(0xABCD0002u);
        writer.Write(entries.Length);
        foreach (var (name, data) in entries)
        {
            using var compressed = new MemoryStream();
            for (var offset = 0; offset < data.Length; offset += 8)
            {
                var count = Math.Min(8, data.Length - offset);
                compressed.WriteByte((byte)((1 << count) - 1));
                compressed.Write(data, offset, count);
            }

            var payload = compressed.ToArray();
            var nameBytes = Encoding.ASCII.GetBytes(name + "\0");
            var nameSize = (nameBytes.Length + 3) & ~3;
            writer.Write(data.Length);
            writer.Write(payload.Length);
            writer.Write(checked((short)nameSize));
            writer.Write((short)0);
            writer.Write(nameBytes);
            writer.Write(new byte[nameSize - nameBytes.Length]);
            writer.Write(payload);
            writer.Write(new byte[((payload.Length + 3) & ~3) - payload.Length]);
        }

        writer.Flush();
        var result = stream.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(result, result.Length);
        return result;
    }

    private static string WriteWad(string directory, string name, params (string Name, byte[] Data)[] entries)
    {
        using var wad = new MemoryStream();
        using var hed = new MemoryStream();
        using var writer = new BinaryWriter(hed);
        foreach (var (entryName, data) in entries)
        {
            var offset = checked((uint)wad.Length);
            wad.Write(data);
            writer.Write(Encoding.ASCII.GetBytes(entryName + "\0"));
            writer.Write(new byte[(4 - hed.Length % 4) % 4]);
            writer.Write(offset);
            writer.Write(checked((uint)data.Length));
        }

        writer.Write((byte)0xFF);
        var path = Path.Combine(directory, name + ".WAD");
        File.WriteAllBytes(path, wad.ToArray());
        File.WriteAllBytes(Path.Combine(directory, name + ".HED"), hed.ToArray());
        return path;
    }

    private static byte[] CreateTriangleCol()
    {
        // Same complete v8 triangle/BSP fixture used by the generic resolver tests.
        const int objectOffset = 32;
        const int vertexOffset = 96;
        const int faceOffset = 144;
        const int bspSizeOffset = 156;
        const int bspLeafOffset = 160;
        const int faceIndexOffset = 180;
        var data = new byte[182];
        BinaryPrimitives.WriteInt32LittleEndian(data, 8);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), 3);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(objectOffset), 0x12345678);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(objectOffset + 6), 3);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(objectOffset + 8), 1);
        for (var axis = 0; axis < 3; axis++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(objectOffset + 16 + axis * 4), -1f);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(objectOffset + 32 + axis * 4), 1f);
        }

        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(vertexOffset + 16), 1f);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(vertexOffset + 32 + 4), 1f);
        for (var index = 0; index < 3; index++)
        {
            data.AsSpan(vertexOffset + index * 16 + 12, 4).Fill(255);
        }

        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(faceOffset + 6), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(faceOffset + 8), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(bspSizeOffset), 20);
        data[bspLeafOffset] = byte.MaxValue;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(bspLeafOffset + 2), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(bspLeafOffset + 8), uint.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(bspLeafOffset + 12), uint.MaxValue);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(faceIndexOffset), 0);
        return data;
    }

    private static byte[] MutateManifest(byte[] data, string defect)
    {
        if (defect.StartsWith("owner-", StringComparison.Ordinal) || defect == "split-ordinary-loader")
        {
            return MutateOwnerManifest(data, defect);
        }

        var qb = ParseCompleteManifest(data);
        var owner = defect == "duplicate-manifest-owner";
        var items = RawManifestItems(qb);
        Assert.Equal(items.Count, items.Select(candidate => candidate.NameChecksum).Distinct().Count());
        var checksum = QbChecksum.HashLower(owner ? "Level_Motox" : "load_level");
        var item = Assert.Single(items, candidate => candidate.Kind == (owner ? QbItemKind.Global : QbItemKind.Script)
                                                     && candidate.NameChecksum == checksum);
        var start = checked((int)qb.Tokens[item.StartTokenIndex].Offset);
        var end = checked((int)qb.Tokens[item.EndTokenIndex].Offset);
        if (defect == "modified-loader")
        {
            var call = qb.Tokens.Skip(item.StartTokenIndex).Take(item.EndTokenIndex - item.StartTokenIndex)
                .First(token =>
                    token.Type == QbTokenType.Name && token.NameChecksum == QbChecksum.HashLower("LoadPipPre"));
            var changed = (byte[])data.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(changed.AsSpan(checked((int)call.Offset) + 1),
                QbChecksum.HashLower("NotLoadPipPre"));
            var parsed = ParseCompleteManifest(changed);
            var changedLoader = Assert.Single(RawManifestItems(parsed), candidate => candidate.Kind == QbItemKind.Script
                && candidate.NameChecksum == checksum);
            var originalCalls = qb.Tokens.Skip(item.StartTokenIndex).Take(item.EndTokenIndex - item.StartTokenIndex)
                .Count(token =>
                    token.Type == QbTokenType.Name && token.NameChecksum == QbChecksum.HashLower("LoadPipPre"));
            var changedTokens = parsed.Tokens.Skip(changedLoader.StartTokenIndex)
                .Take(changedLoader.EndTokenIndex - changedLoader.StartTokenIndex).ToArray();
            Assert.Equal(originalCalls - 1, changedTokens.Count(token => token.Type == QbTokenType.Name
                                                                         && token.NameChecksum ==
                                                                         QbChecksum.HashLower("LoadPipPre")));
            Assert.Single(changedTokens, token => token.Type == QbTokenType.Name
                                                  && token.NameChecksum == QbChecksum.HashLower("NotLoadPipPre"));
            Assert.Equal(data.Length, changed.Length);
            return changed;
        }

        var duplicate = defect != "missing-loader";
        byte[] mutated = duplicate
            ? [.. data[..end], .. data[start..end], .. data[end..]]
            : [.. data[..start], .. data[end..]];
        var expectedCount = duplicate ? 2 : 0;
        var mutatedItems = RawManifestItems(ParseCompleteManifest(mutated));
        Assert.Equal(expectedCount, mutatedItems.Count(candidate => candidate.Kind == item.Kind
                                                                    && candidate.NameChecksum == checksum));
        Assert.Equal(items.Count + (duplicate ? 1 : -1), mutatedItems.Count);
        Assert.Equal(items.Where(candidate => candidate.NameChecksum != checksum)
                .Select(candidate => (candidate.Kind, candidate.NameChecksum)),
            mutatedItems.Where(candidate => candidate.NameChecksum != checksum)
                .Select(candidate => (candidate.Kind, candidate.NameChecksum)));
        return mutated;
    }

    private static byte[] MutateOwnerManifest(byte[] data, string defect)
    {
        var qb = ParseCompleteManifest(data);
        var items = RawManifestItems(qb);
        Assert.Equal(items.Count, items.Select(item => item.NameChecksum).Distinct().Count());
        var owner = Assert.Single(items, item => item.Kind == QbItemKind.Global
                                                 && item.NameChecksum == QbChecksum.HashLower("Level_Motox"));
        if (defect is "owner-scalar-eol-alias" or "owner-scalar-numbered-eol-alias")
        {
            var lineType = defect == "owner-scalar-eol-alias"
                ? QbTokenType.EndOfLine
                : QbTokenType.EndOfLineNumber;
            byte[] line = lineType == QbTokenType.EndOfLine
                ? [(byte)lineType]
                : [(byte)lineType, 1, 0, 0, 0];
            // Preserve all thirteen original owners and every loader verbatim.
            // Runtime Name/EOL/Equals syntax still replaces the owner with 1.
            var duplicateScalar = Insert(data, data.Length - 1,
            [
                .. NameToken(owner.NameChecksum), .. line, (byte)QbTokenType.Equals,
                (byte)QbTokenType.Integer, 1, 0, 0, 0, (byte)QbTokenType.EndOfLine
            ]);
            Assert.Equal(data[..^1], duplicateScalar[..(data.Length - 1)]);
            var parsedDuplicate = ParseCompleteManifest(duplicateScalar);
            var suffix = parsedDuplicate.Tokens.Skip(qb.Tokens.Count - 1).ToArray();
            Assert.Equal([
                    QbTokenType.Name, lineType, QbTokenType.Equals,
                    QbTokenType.Integer, QbTokenType.EndOfLine, QbTokenType.EndOfFile
               ],
                suffix.Select(static token => token.Type));
            Assert.Equal(owner.NameChecksum, suffix[0].NameChecksum);
            return duplicateScalar;
        }

        var ownerTokens = qb.Tokens.Skip(owner.StartTokenIndex)
            .Take(owner.EndTokenIndex - owner.StartTokenIndex).ToArray();
        var open = ownerTokens.First(static token => token.Type == QbTokenType.StartStruct);
        var close = ownerTokens.Last(static token => token.Type == QbTokenType.EndStruct);
        var changed = (byte[])data.Clone();
        byte[] mutated;
        switch (defect)
        {
            case "owner-to-array":
                changed[checked((int)open.Offset)] = (byte)QbTokenType.StartArray;
                changed[checked((int)close.Offset)] = (byte)QbTokenType.EndArray;
                mutated = changed;
                break;
            case "owner-removed-level-colpre":
                foreach (var field in new[] { "level", "colpre" })
                {
                    var token = Field(field);
                    BinaryPrimitives.WriteUInt32LittleEndian(changed.AsSpan(checked((int)token.Offset) + 1),
                        QbChecksum.HashLower("removed_" + field));
                }

                mutated = changed;
                break;
            case "owner-unnamed-nested":
                // A balanced unnamed structure can inject components at runtime;
                // being parseable and containing familiar field names is not proof.
                var nested = new[] { (byte)QbTokenType.StartStruct }
                    .Concat(FieldBytes("level")).Concat(FieldBytes("colpre"))
                    .Append((byte)QbTokenType.EndStruct).ToArray();
                mutated = Insert(data, checked((int)close.Offset), nested);
                break;
            case "owner-scalar-alias":
                mutated = Insert(data, checked((int)qb.Tokens[owner.EndTokenIndex].Offset),
                [
                    .. NameToken(owner.NameChecksum), (byte)QbTokenType.Equals,
                    .. NameToken(QbChecksum.HashLower("Level_Alc")), (byte)QbTokenType.EndOfLine
                ]);
                break;
            case "owner-script-alias":
                mutated = Insert(data, checked((int)qb.Tokens[owner.EndTokenIndex].Offset),
                [
                    (byte)QbTokenType.KeywordScript, .. NameToken(owner.NameChecksum),
                    (byte)QbTokenType.EndOfLine, (byte)QbTokenType.KeywordEndScript,
                    (byte)QbTokenType.EndOfLine
                ]);
                break;
            case "split-ordinary-loader":
                var loadFieldIndex = Array.IndexOf(ownerTokens, Field("load_script"));
                var loadChecksum = ownerTokens[loadFieldIndex + 2].NameChecksum;
                var loader = Assert.Single(items, item => item.Kind == QbItemKind.Script
                                                          && item.NameChecksum == loadChecksum);
                var call = qb.Tokens.Skip(loader.StartTokenIndex).Take(loader.EndTokenIndex - loader.StartTokenIndex)
                    .Single(token =>
                        token.Type == QbTokenType.Name && token.NameChecksum == QbChecksum.HashLower("load_level"));
                var callIndex = qb.Tokens.IndexOf(call);
                Assert.Equal(QbTokenType.Name, qb.Tokens[callIndex + 1].Type);
                Assert.Equal(owner.NameChecksum, qb.Tokens[callIndex + 1].NameChecksum);
                mutated = Insert(data, checked((int)call.Offset) + 5, [(byte)QbTokenType.EndOfLine]);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(defect));
        }

        // These are valid token-stream mutations, not generic damaged-file cases.
        var parsed = ParseCompleteManifest(mutated);
        var changedItems = RawManifestItems(parsed);
        var changedOwner = Assert.Single(changedItems, item => item.Kind == QbItemKind.Global
                                                               && item.NameChecksum == owner.NameChecksum
                                                               && parsed.Tokens[item.StartTokenIndex + 2].Type is
                                                                   QbTokenType.StartStruct or QbTokenType.StartArray);
        var changedOwnerTokens = parsed.Tokens.Skip(changedOwner.StartTokenIndex)
            .Take(changedOwner.EndTokenIndex - changedOwner.StartTokenIndex).ToArray();
        Assert.Equal(items.Count + (defect is "owner-scalar-alias" or "owner-script-alias" ? 1 : 0),
            changedItems.Count);
        switch (defect)
        {
            case "owner-to-array":
                Assert.Equal(QbTokenType.StartArray, changedOwnerTokens[2].Type);
                Assert.Single(changedOwnerTokens, token => token.Type == QbTokenType.EndArray);
                Assert.DoesNotContain(changedOwnerTokens,
                    token => token.Type is QbTokenType.StartStruct or QbTokenType.EndStruct);
                break;
            case "owner-removed-level-colpre":
                foreach (var field in new[] { "level", "colpre" })
                {
                    Assert.DoesNotContain(changedOwnerTokens, token => token.Type == QbTokenType.Name
                                                                       && token.NameChecksum ==
                                                                       QbChecksum.HashLower(field));
                    Assert.Single(changedOwnerTokens, token => token.Type == QbTokenType.Name
                                                               && token.NameChecksum ==
                                                               QbChecksum.HashLower("removed_" + field));
                }

                break;
            case "owner-unnamed-nested":
                Assert.Equal(2, changedOwnerTokens.Count(token => token.Type == QbTokenType.StartStruct));
                Assert.Equal(2, changedOwnerTokens.Count(token => token.Type == QbTokenType.EndStruct));
                var nestedIndex =
                    Array.FindLastIndex(changedOwnerTokens, token => token.Type == QbTokenType.StartStruct);
                Assert.Equal(QbChecksum.HashLower("level"), changedOwnerTokens[nestedIndex + 1].NameChecksum);
                Assert.Equal(QbChecksum.HashLower("colpre"), changedOwnerTokens[nestedIndex + 4].NameChecksum);
                Assert.Equal(QbTokenType.EndStruct, changedOwnerTokens[nestedIndex + 7].Type);
                break;
            case "owner-scalar-alias":
                var alias = Assert.Single(changedItems, item => item.Kind == QbItemKind.Global
                                                                && item.NameChecksum == owner.NameChecksum
                                                                && parsed.Tokens[item.StartTokenIndex + 2].Type ==
                                                                QbTokenType.Name);
                Assert.Equal(QbChecksum.HashLower("Level_Alc"), parsed.Tokens[alias.StartTokenIndex + 2].NameChecksum);
                break;
            case "owner-script-alias":
                var aliasScript = Assert.Single(changedItems, item => item.Kind == QbItemKind.Script
                                                                      && item.NameChecksum == owner.NameChecksum);
                Assert.Equal(QbTokenType.KeywordEndScript, parsed.Tokens[aliasScript.StartTokenIndex + 3].Type);
                break;
            case "split-ordinary-loader":
                var fieldIndex = Array.IndexOf(ownerTokens, Field("load_script"));
                var splitLoader = Assert.Single(changedItems, item => item.Kind == QbItemKind.Script
                                                                      && item.NameChecksum ==
                                                                      ownerTokens[fieldIndex + 2].NameChecksum);
                var changedCall = Assert.Single(parsed.Tokens.Skip(splitLoader.StartTokenIndex)
                    .Take(splitLoader.EndTokenIndex - splitLoader.StartTokenIndex), token =>
                    token.Type == QbTokenType.Name
                    && token.NameChecksum == QbChecksum.HashLower("load_level"));
                var changedCallIndex = parsed.Tokens.IndexOf(changedCall);
                Assert.Equal(QbTokenType.EndOfLine, parsed.Tokens[changedCallIndex + 1].Type);
                Assert.Equal(QbTokenType.Name, parsed.Tokens[changedCallIndex + 2].Type);
                Assert.Equal(owner.NameChecksum, parsed.Tokens[changedCallIndex + 2].NameChecksum);
                break;
        }

        return mutated;

        QbToken Field(string name)
        {
            return Assert.Single(ownerTokens, token => token.Type == QbTokenType.Name
                                                       && token.NameChecksum == QbChecksum.HashLower(name));
        }

        byte[] FieldBytes(string name)
        {
            var index = qb.Tokens.IndexOf(Field(name));
            Assert.Equal(QbTokenType.Equals, qb.Tokens[index + 1].Type);
            Assert.True(qb.Tokens[index + 2].Type is QbTokenType.String or QbTokenType.LocalString
                or QbTokenType.Name or QbTokenType.Enum);
            return data[checked((int)qb.Tokens[index].Offset)..checked((int)qb.Tokens[index + 3].Offset)];
        }

        static byte[] NameToken(uint checksum)
        {
            var bytes = new byte[5];
            bytes[0] = (byte)QbTokenType.Name;
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(1), checksum);
            return bytes;
        }

        static byte[] Insert(byte[] original, int offset, byte[] extra)
        {
            return [.. original[..offset], .. extra, .. original[offset..]];
        }
    }

    private static QbFile ParseCompleteManifest(byte[] data)
    {
        var qb = QbFile.Parse(data);
        Assert.NotEmpty(qb.Tokens);
        Assert.Equal(QbTokenType.EndOfFile, qb.Tokens[^1].Type);
        Assert.Equal(data.Length - 1L, qb.Tokens[^1].Offset);
        return qb;
    }

    // QbFile.Items is deliberately not used: its general-purpose classic-QB
    // indexer does not delimit these shipping numbered-EOL globals. Mutations
    // need only explicit script headers and balanced top-level literal values.
    private static List<RawManifestItem> RawManifestItems(QbFile qb)
    {
        var tokens = qb.Tokens;
        var items = new List<RawManifestItem>();
        for (var index = 0; index < tokens.Count - 1;)
        {
            var start = index;
            if (tokens[index].Type == QbTokenType.KeywordScript)
            {
                Assert.Equal(QbTokenType.Name, tokens[++index].Type);
                var checksum = tokens[index++].NameChecksum;
                var stack = new Stack<QbTokenType>();
                while (index < tokens.Count && tokens[index].Type != QbTokenType.KeywordEndScript)
                {
                    Assert.False(tokens[index].Type is QbTokenType.KeywordScript or QbTokenType.EndOfFile);
                    Balance(tokens[index++].Type, stack);
                }

                Assert.True(index < tokens.Count, "Unterminated fixture script");
                Assert.Empty(stack);
                index = SkipLineEnd(index + 1);
                items.Add(new RawManifestItem(QbItemKind.Script, checksum, start, index));
            }
            else if (tokens[index].Type == QbTokenType.Name && index + 2 < tokens.Count
                                                            && tokens[index + 1].Type == QbTokenType.Equals)
            {
                var checksum = tokens[index].NameChecksum;
                index += 2;
                var stack = new Stack<QbTokenType>();
                if (tokens[index].Type is QbTokenType.StartStruct or QbTokenType.StartArray)
                {
                    do
                    {
                        Assert.True(index < tokens.Count, "Unterminated fixture container");
                        Assert.False(tokens[index].Type is QbTokenType.KeywordScript or QbTokenType.KeywordEndScript
                            or QbTokenType.EndOfFile);
                        Balance(tokens[index++].Type, stack);
                    } while (stack.Count != 0);
                }
                else
                {
                    while (index < tokens.Count && tokens[index].Type is not
                               (QbTokenType.EndOfLine or QbTokenType.EndOfLineNumber or QbTokenType.EndOfFile))
                    {
                        Assert.False(tokens[index].Type is QbTokenType.KeywordScript or QbTokenType.KeywordEndScript);
                        Balance(tokens[index++].Type, stack);
                    }

                    Assert.Empty(stack);
                }

                index = SkipLineEnd(index);
                items.Add(new RawManifestItem(QbItemKind.Global, checksum, start, index));
            }
            else
            {
                Assert.False(tokens[index].Type is QbTokenType.StartStruct or QbTokenType.EndStruct
                    or QbTokenType.StartArray or QbTokenType.EndArray or QbTokenType.KeywordEndScript);
                index++;
            }
        }

        return items;

        int SkipLineEnd(int index)
        {
            while (index < tokens.Count && tokens[index].Type is QbTokenType.EndOfLine or QbTokenType.EndOfLineNumber)
            {
                index++;
            }

            return index;
        }

        static void Balance(QbTokenType type, Stack<QbTokenType> stack)
        {
            if (type is QbTokenType.StartStruct or QbTokenType.StartArray)
            {
                stack.Push(type == QbTokenType.StartStruct ? QbTokenType.EndStruct : QbTokenType.EndArray);
            }
            else if (type is QbTokenType.EndStruct or QbTokenType.EndArray)
            {
                Assert.NotEmpty(stack);
                Assert.Equal(stack.Pop(), type);
            }
        }
    }

    private static void AssertGlbProvenance(byte[] glb, Thps4Ps2CollisionOverlayMetadata[] expected)
    {
        var jsonLength = BinaryPrimitives.ReadInt32LittleEndian(glb.AsSpan(12));
        using var json = JsonDocument.Parse(glb.AsMemory(20, jsonLength));
        var root = json.RootElement;
        var sceneIndex = root.TryGetProperty("scene", out var selected) ? selected.GetInt32() : 0;
        var scene = root.GetProperty("scenes")[sceneIndex];
        if (expected.Length == 0)
        {
            Assert.False(scene.TryGetProperty("extras", out var extras)
                         && extras.TryGetProperty("neversoftThps4Ps2Collision", out _));
            return;
        }

        var records = scene.GetProperty("extras").GetProperty("neversoftThps4Ps2Collision");
        Assert.Equal(expected.Length, records.GetArrayLength());
        for (var index = 0; index < expected.Length; index++)
        {
            Assert.Equal("thps4_ps2_collision_overlay", records[index].GetProperty("kind").GetString());
            Assert.Equal(expected[index].StructureName, records[index].GetProperty("structureName").GetString());
            Assert.Equal(expected[index].OwnerName, records[index].GetProperty("ownerName").GetString());
            Assert.Equal(expected[index].CompanionName, records[index].GetProperty("companionName").GetString());
            Assert.Equal(expected[index].IsDictionary, records[index].GetProperty("isDictionary").GetBoolean());
            Assert.Equal(expected[index].MatchedRenderObjects,
                records[index].GetProperty("matchedRenderObjects").GetInt32());
        }
    }

    private static void CopyFile(string source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(source, destination, true);
    }

    private static void WriteFile(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
    }

    private sealed record RawManifestItem(QbItemKind Kind, uint NameChecksum, int StartTokenIndex, int EndTokenIndex);

    private sealed record DocumentState(
        ModelMesh[] Meshes,
        ModelNode[] Nodes,
        ModelScene[] Scenes,
        RenderMaterial[] Materials,
        ModelTexture[] Textures,
        NativeRenderMetadata[] Metadata,
        int Triangles,
        int[][] SceneRoots,
        int[][] NodeChildren)
    {
        internal static DocumentState Capture(ModelDocument document)
        {
            return new DocumentState(document.Meshes.ToArray(),
                document.Nodes.ToArray(), document.Scenes.ToArray(), document.Materials.ToArray(),
                document.Textures.ToArray(), document.NativeMetadata.ToArray(), document.TriangleCount,
                document.Scenes.Select(static scene => scene.RootNodeIndices.ToArray()).ToArray(),
                document.Nodes.Select(static node => node.ChildNodeIndices.ToArray()).ToArray());
        }

        internal void AssertUnchanged(ModelDocument document)
        {
            Assert.Equal(Triangles, document.TriangleCount);
            AssertSameItems(Meshes, document.Meshes);
            AssertSameItems(Nodes, document.Nodes);
            AssertSameItems(Scenes, document.Scenes);
            AssertSameItems(Materials, document.Materials);
            AssertSameItems(Textures, document.Textures);
            AssertSameItems(Metadata, document.NativeMetadata);
            for (var index = 0; index < SceneRoots.Length; index++)
            {
                Assert.Equal(SceneRoots[index], document.Scenes[index].RootNodeIndices);
            }

            for (var index = 0; index < NodeChildren.Length; index++)
            {
                Assert.Equal(NodeChildren[index], document.Nodes[index].ChildNodeIndices);
            }
        }

        private static void AssertSameItems<T>(IReadOnlyList<T> expected, IReadOnlyList<T> actual) where T : class
        {
            Assert.Equal(expected.Count, actual.Count);
            for (var index = 0; index < expected.Count; index++)
            {
                Assert.Same(expected[index], actual[index]);
            }
        }
    }

    private sealed class CopiedFixture : IDisposable
    {
        private readonly TempDirectory _directory = new();

        internal CopiedFixture(Thps4Ps2LevelManifest.CollisionResolved resolved)
        {
            var composition = resolved.Composition;
            var sourceRoot = Directory.GetParent(Path.GetDirectoryName(composition.ManifestPath)!)!.FullName;
            try
            {
                MainPath = Copy(composition.LevelScenePath);
                ManifestPath = Copy(composition.ManifestPath);
                MainPackagePath = Copy(resolved.MainPackagePath);
                SkyPath = composition.SkyScenePath == null ? null : Copy(composition.SkyScenePath);
                if (composition.OuterShellScenePath != null)
                {
                    Copy(composition.OuterShellScenePath);
                }

                ShellPackagePath = resolved.OuterShellPackagePath == null ? null : Copy(resolved.OuterShellPackagePath);
            }
            catch
            {
                _directory.Dispose();
                throw;
            }

            string Copy(string source)
            {
                var relative = Path.GetRelativePath(sourceRoot, source);
                Assert.False(Path.IsPathRooted(relative) || relative.StartsWith("..", StringComparison.Ordinal));
                var target = Path.Combine(_directory.Path, "SKATE4", relative);
                CopyFile(source, target);
                return target;
            }
        }

        internal string MainPath { get; }
        internal string ManifestPath { get; }
        internal string MainPackagePath { get; }
        internal string? ShellPackagePath { get; }
        internal string? SkyPath { get; }

        public void Dispose()
        {
            _directory.Dispose();
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        private readonly string _outputRoot = FindOutputRoot();

        internal TempDirectory()
        {
            Path = System.IO.Path.GetFullPath(System.IO.Path.Combine(_outputRoot,
                "nmt-thps4-ps2-overlay-" + Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(Path);
        }

        internal string Path { get; }

        public void Dispose()
        {
            var target = System.IO.Path.GetFullPath(Path);
            Assert.Equal(_outputRoot, System.IO.Path.GetDirectoryName(target));
            Directory.Delete(target, true);
        }

        private static string FindOutputRoot()
        {
            for (DirectoryInfo? directory = new(AppContext.BaseDirectory);
                 directory != null;
                 directory = directory.Parent)
            {
                if (Directory.Exists(System.IO.Path.Combine(directory.FullName, "src", "NeversoftMultitool"))
                    && Directory.Exists(System.IO.Path.Combine(directory.FullName, "tests",
                        "NeversoftMultitool.Tests")))
                {
                    return System.IO.Path.Combine(directory.FullName, "TestOutput");
                }
            }

            throw new DirectoryNotFoundException("Could not locate the repository TestOutput directory.");
        }
    }
}