using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Trg;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Compatibility evidence from the preserved N-Gage DTRZ, including companion reads.</summary>
public sealed class NgageAssetCompatibilityTests(TestPaths paths)
{
    [CorpusFact]
    public void TriggerCorpus_PreservesNodesIncludingKnownShortTailRecords()
    {
        var backend = OpenCorpus();
        using var archive = backend.FileSystem;
        var files = backend.Entries.Where(entry => entry.Name.EndsWith(".trg", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.Equal(13, files.Length);
        var nodeCount = 0;
        var railCount = 0;
        var rawRecords = new List<string>();
        foreach (var entry in files)
        {
            using var reader = new BinaryReader(new MemoryStream(backend.ReadEntryBytes(entry)));
            var file = TrgFile.Parse(reader, entry.Name);
            nodeCount += file.Nodes.Count;
            foreach (var rail in file.Nodes.Where(node => node.TypeId is 10 or 11))
            {
                railCount++;
                Assert.Null(rail.RawHex);
                Assert.NotNull(rail.Position);
                Assert.NotNull(rail.TerrainType);
            }

            foreach (var node in file.Nodes.Where(node => node.RawHex != null))
            {
                rawRecords.Add($"{Path.GetFileName(entry.Name).ToLowerInvariant()}:{node.Index}");
                if (node.Type == "RAILDEF")
                {
                    Assert.NotNull(node.Position);
                }
                else
                {
                    Assert.Equal("FFFF", node.RawHex);
                }
            }
        }

        Assert.Equal(9_231, nodeCount);
        Assert.Equal(3_922, railCount);
        Assert.Equal(["skph_t.trg:733", "skph_t.trg:863"], rawRecords.Order());
    }

    [CorpusFact]
    public void UnresolvedAuthoredModels_AreAbsentFromTheEntireImportedMeshCorpus()
    {
        var backend = OpenCorpus();
        using var archive = backend.FileSystem;
        var hashes = backend.Entries.Where(entry => entry.Name.EndsWith(".psx", StringComparison.OrdinalIgnoreCase))
            .Select(entry => PsxMeshFile.Parse(backend.ReadEntryBytes(entry)))
            .Where(file => file != null).SelectMany(file => file!.MeshNameHashes).ToHashSet();
        // SkHan node299; SkWare nodes126/127/129/130 and133/134/135/136.
        // These are source-content gaps, not permission to borrow arbitrary meshes.
        Assert.DoesNotContain(0x648403F0u, hashes);
        Assert.DoesNotContain(0xDFAB78F7u, hashes);
        Assert.DoesNotContain(0xCD5EBCC3u, hashes);
    }

    [CorpusFact]
    public void EveryGeometryMember_HasFiniteVerticesAndResolvedFacesAndStitches()
    {
        var backend = OpenCorpus();
        using var archive = backend.FileSystem;
        var files = backend.Entries.Where(entry => entry.Name.EndsWith(".psx", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.Equal(88, files.Length);
        var geometryCount = 0;
        foreach (var entry in files)
        {
            var file = PsxMeshFile.Parse(backend.ReadEntryBytes(entry));
            if (file == null)
            {
                continue; // The remaining 19 members are texture libraries.
            }

            geometryCount++;
            foreach (var mesh in file.Meshes)
            {
                Assert.True(mesh.StitchFailureCount == 0, entry.Name);
                foreach (var vertex in mesh.Vertices)
                {
                    Assert.True(float.IsFinite(vertex.X) && float.IsFinite(vertex.Y) && float.IsFinite(vertex.Z),
                        entry.Name);
                }

                foreach (var face in mesh.Faces.Concat(mesh.InvisibleFaces))
                {
                    Assert.True(face.Index0 < mesh.Vertices.Count && face.Index1 < mesh.Vertices.Count &&
                                face.Index2 < mesh.Vertices.Count &&
                                (!face.IsQuad || face.Index3 < mesh.Vertices.Count), entry.Name);
                }
            }
        }

        Assert.Equal(69, geometryCount);
    }

    [CorpusFact]
    public void AnimationTables_DecodeEveryDeclaredSlotWithinItsChunk()
    {
        var backend = OpenCorpus();
        using var archive = backend.FileSystem;
        var banks = 0;
        var directBanks = 0;
        var clips = 0;
        var frames = 0;
        foreach (var entry in backend.Entries.Where(entry =>
                     entry.Name.EndsWith(".psx", StringComparison.OrdinalIgnoreCase)))
        {
            var data = backend.ReadEntryBytes(entry);
            var mesh = PsxMeshFile.Parse(data);
            if (mesh == null)
            {
                continue;
            }

            var file = PsxAnimFile.Parse(data, mesh.Objects.Count);
            if (file == null)
            {
                continue;
            }

            banks++;
            if (file.IsDirectMatrix)
            {
                directBanks++;
            }

            Assert.Equal(file.NumStreamsDeclared, file.Entries.Count);
            Assert.True(PsxMeshFile.TryGetAnimChunkTag(data, out _, out var chunkOffset));
            var chunkLength = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(chunkOffset - 4));
            foreach (var slot in file.Entries)
            {
                // The native bit reader uses a three-byte lookahead, including
                // at the last channel. Allow that lookahead while verifying
                // the actual consumed extent against this slot's boundary.
                var end = file.Entries.Where(other => other.PoolOffset > slot.PoolOffset)
                    .Select(other => other.PoolOffset).DefaultIfEmpty(chunkLength).Min();
                var bytes = file.Pool.Span[slot.PoolOffset..];
                var consumed = file.IsDirectMatrix
                    ? mesh.Objects.Count *
                      PsxAnimDecoder.GetDirectMatrixStoredFrameCount(slot.FrameCount, slot.TweenFlag) * 24
                    : 0;
                var animation = file.IsDirectMatrix
                    ? PsxAnimDecoder.DecodeDirectMatrix(bytes, mesh.Objects.Count, slot.FrameCount, slot.TweenFlag)
                    : PsxAnimDecoder.Decode(bytes, mesh.Objects.Count, slot.FrameCount, out consumed);
                Assert.InRange(consumed, 1, end - slot.PoolOffset);
                Assert.Equal(mesh.Objects.Count, animation.BoneCount);
                Assert.Equal(slot.FrameCount, animation.FrameCount);
                clips++;
                frames += animation.FrameCount;
            }
        }

        Assert.Equal(26, banks);
        Assert.Equal(3, directBanks);
        Assert.Equal(950, clips);
        Assert.Equal(23_598, frames);
    }

    [CorpusTheory]
    [InlineData("SkVans.psx", "SkVans_O.psx", 2, 2, 0, 0)]
    [InlineData("SkDown.psx", "SkDown_O.psx", 5, 23, 19, 22)]
    [InlineData("SkHan_2.psx", "SkHan_O2.psx", 20, 72, 53, 17)]
    [InlineData("SkWare.psx", "SkWare_O.psx", 25, 31, 30, 12)]
    public void ArchiveCompanions_PreserveBankAndTriggerPlacements(
        string name, string bankName, int objects, int placements, int triggered, int pickups)
    {
        var backend = OpenCorpus();
        using var archive = backend.FileSystem;
        var source = Source(backend, name);
        Assert.True(MeshCompanionResolver.TryResolvePsxLevelCompanions(source, name, out var companions));
        Assert.Equal(bankName.ToLowerInvariant(), companions.BankCompanionName.ToLowerInvariant());
        var bank = Assert.IsType<PsxMeshFile>(PsxMeshFile.Parse(source.TryReadCompanion(bankName)!));
        var trg = PsxLevelObjectPlacementResolver.TryLoadTriggerCompanion(source, companions.LevelStem);
        Assert.NotNull(trg);
        Assert.Equal(objects, bank.Objects.Count);

        // The static bank itself must retain every authored object translation.
        var staticPlacements = PsxLevelObjectPlacementResolver.Resolve(null, bank);
        Assert.Equal(objects, staticPlacements.Count);
        for (var index = 0; index < bank.Objects.Count; index++)
        {
            var placement = Assert.Single(staticPlacements[index]);
            var obj = bank.Objects[index];
            var divisor = 4096f * bank.TranslationDivisor;
            Assert.Equal(new Vector3(obj.RawX / divisor, -obj.RawY / divisor, -obj.RawZ / divisor),
                placement.Transform.Translation);
        }

        var resolved = PsxLevelObjectPlacementResolver.Resolve(trg, bank);
        Assert.Equal(placements, resolved.Values.Sum(value => value.Count));
        Assert.Equal(triggered, resolved.Values.Sum(value => value.Count(item => item.TriggerNodeIndex >= 0)));
        foreach (var placement in resolved.Values.SelectMany(value => value).Where(item => item.TriggerNodeIndex >= 0))
        {
            var node = trg.Nodes[placement.TriggerNodeIndex];
            Assert.NotNull(node.Position);
            var expected = new Vector3(node.Position.RawX, -node.Position.RawY, -node.Position.RawZ) /
                           bank.TranslationDivisor;
            Assert.Equal(expected, placement.Transform.Translation);
            Assert.True(Matrix4x4.Decompose(placement.Transform, out var scale, out var rotation, out _));
            Assert.InRange(Vector3.Distance(Vector3.One, scale), 0, 0.00001f);
            Assert.InRange(MathF.Abs(rotation.Length() - 1), 0, 0.00001f);
        }

        var level = Assert.IsType<PsxMeshFile>(PsxMeshFile.Parse(source.ReadBytes()));
        var items = Assert.IsType<PsxMeshFile>(PsxMeshFile.Parse(source.TryReadCompanion("items.psx")!));
        Assert.Equal(pickups,
            PsxPowerupPlacementResolver.Resolve(trg, items, level.TranslationDivisor)?.Values
                .Sum(value => value.Count) ?? 0);
    }

    [CorpusTheory]
    [InlineData("SkDown_2.psx")]
    [InlineData("SkVen_2.psx")]
    public void BootScriptWithNoBank_DoesNotBorrowAnUnregisteredSinglePlayerBank(string name)
    {
        var backend = OpenCorpus();
        using var archive = backend.FileSystem;
        Assert.True(
            MeshCompanionResolver.TryResolvePsxLevelCompanions(Source(backend, name), name, out var companions));
        Assert.Empty(companions.BankCompanionName);
    }

    [CorpusTheory]
    [InlineData("SkVans.psx", 2_691, 2)]
    [InlineData("SkSF.psx", 11_005, 1)]
    public void SceneConversion_PreservesGeometryAndStoredBankPositionsWithoutInventedSkyLayers(
        string name, int triangles, int formerSkyLayers)
    {
        var backend = OpenCorpus();
        using var archive = backend.FileSystem;
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = Source(backend, name),
            FileName = name,
            OutputStem = Path.GetFileNameWithoutExtension(name),
            SourceKind = ModelSourceKind.Psx,
            IncludeLevelObjects = true
        });
        Assert.Equal(triangles, document.TriangleCount);
        Assert.DoesNotContain(document.Meshes, mesh => mesh.Name.StartsWith("sky__", StringComparison.Ordinal));
        Assert.Empty(document.Meshes.SelectMany(mesh => mesh.Primitives)
            .SelectMany(primitive => primitive.NativeMetadata).OfType<PsxSkyRenderMetadata>());

        var source = Source(backend, name);
        Assert.True(MeshCompanionResolver.TryResolvePsxLevelCompanions(source, name, out var companions));
        var bank = Assert.IsType<PsxMeshFile>(
            PsxMeshFile.Parse(source.TryReadCompanion(companions.BankCompanionName)!));
        var level = Assert.IsType<PsxMeshFile>(PsxMeshFile.Parse(source.ReadBytes()));
        var trigger = PsxLevelObjectPlacementResolver.TryLoadTriggerCompanion(source, companions.LevelStem);
        Assert.NotNull(trigger);
        Assert.True(NgageSceneProfile.UsesExplicitSkyBindings(source, trigger));
        var geometric = PsxSkyDomeClassifier.Classify(level, bank, trigger);
        Assert.NotNull(geometric);
        Assert.Equal(formerSkyLayers, geometric.ObjectIndices.Count);
        var placements = PsxLevelObjectPlacementResolver.Resolve(trigger, bank);
        foreach (var index in geometric.ObjectIndices)
        {
            var placement = Assert.Single(placements[index]);
            var node = Assert.Single(document.Nodes, node => node.Name == $"objects_{index:D3}");
            Assert.Equal(placement.Transform, node.Transform);
            Assert.Equal(PsxMeshSemantics.ToGltfPosition(PsxMeshSemantics.GetObjectOffset(bank, bank.Objects[index])),
                node.Transform.Translation);
        }

        Assert.Equal(PsxSkyDomeClassifier.FindSkyColor(trigger),
            document.NativeMetadata.OfType<PsxSkyBackdropMetadata>().SingleOrDefault()?.SkyColor);
    }

    [CorpusFact]
    public void NativeSkyProfile_RecognizesAllOriginalTriggersAndRejectsAnyChangedRevision()
    {
        var backend = OpenCorpus();
        using var archive = backend.FileSystem;
        var entries = backend.Entries.Where(entry => entry.Name.EndsWith(".trg", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.Equal(13, entries.Length);
        foreach (var entry in entries)
        {
            var data = backend.ReadEntryBytes(entry);
            Assert.True(NgageSceneProfile.IsKnownTriggerRevision(data), entry.Name);
            // Identity must include headers, interior records and EOF, not a
            // basename or a short format signature shared with the PS1 builds.
            foreach (var offset in new[] { 0, data.Length / 2, data.Length - 1 })
            {
                var changed = (byte[])data.Clone();
                changed[offset] ^= 1;
                Assert.False(NgageSceneProfile.IsKnownTriggerRevision(changed), $"{entry.Name}:{offset}");
            }

            Assert.False(NgageSceneProfile.IsKnownTriggerRevision(data.AsSpan(0, data.Length - 1)));
            Assert.False(NgageSceneProfile.IsKnownTriggerRevision([.. data, 0]));
        }
    }

    [CorpusTheory]
    [InlineData("Tony Hawk's Pro Skater (1999-9-29, PSX - Final)", 9)]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)", 25)]
    public void NativeSkyProfile_DoesNotChangeMainPs1FinalScenes(string build, int expectedFiles)
    {
        Assert.SkipWhen(paths.SampleBuildsDir == null, "Sample builds unavailable.");
        var directory = Path.Combine(paths.SampleBuildsDir!, build, "CD");
        Assert.SkipWhen(!Directory.Exists(directory), "PS1 final corpus unavailable.");
        var files = Directory.GetFiles(directory, "*.trg", SearchOption.TopDirectoryOnly);
        Assert.Equal(expectedFiles, files.Length);
        foreach (var file in files)
        {
            Assert.False(NgageSceneProfile.IsKnownTriggerRevision(File.ReadAllBytes(file)), file);
        }
    }

    private static ArchiveAssetSource Source(ArchiveAssetBackend backend, string name)
    {
        var entry = backend.FindEntry(name);
        Assert.NotNull(entry);
        return new ArchiveAssetSource(backend, entry);
    }

    private ArchiveAssetBackend OpenCorpus()
    {
        var root = paths.SampleBuildsDir;
        Assert.SkipWhen(root == null || !File.Exists(Path.Combine(root, "mobile-catalog.json")),
            "Imported mobile corpus unavailable.");
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "mobile-catalog.json")));
        var variant = catalog.RootElement.GetProperty("variants").EnumerateArray().FirstOrDefault(item =>
            item.GetProperty("status").GetString() == "imported" &&
            item.GetProperty("title").GetProperty("platform").GetString() == "N-Gage");
        Assert.SkipWhen(variant.ValueKind == JsonValueKind.Undefined, "Imported N-Gage corpus unavailable.");
        var directory = Path.Combine(root, variant.GetProperty("outputPath").GetString()!);
        var path = Directory.GetFiles(directory, "game_data.dz", SearchOption.AllDirectories).Single();
        return Assert.IsType<ArchiveAssetBackend>(ArchiveAssetBackend.TryOpen(path));
    }
}