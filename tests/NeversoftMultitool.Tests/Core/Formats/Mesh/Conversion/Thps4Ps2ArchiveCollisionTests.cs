using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Thps4Ps2ArchiveCollisionTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater 4 (2002-9-30, PS2 - Final)";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [CorpusTheory]
    [InlineData("alc", 1)]
    [InlineData("sk4ed", 2)]
    [InlineData("sk4ed2", 2)]
    public void OriginalWadMatchesExtractedOverlayAndRetainsCallerOwner(string owner, int count)
    {
        var wadPath = paths.FindSampleFile(Build, "SKATE4.WAD");
        Assert.SkipWhen(wadPath == null, "THPS4 PS2 original WAD is unavailable");
        var loose = FindLoose(owner);
        var backend = ArchiveAssetBackend.TryOpen(wadPath);
        Assert.NotNull(backend);
        using var lifetime = backend.FileSystem;
        var source = Source(backend, $"levels/{owner}/{owner}.geom.ps2");
        using var cursor = source.OpenRead(Token);
        var first = cursor.ReadByte();
        Assert.True(CollisionOverlayResolver.HasSupportedCompanion(
            source, source.EntryName, ModelSourceKind.Ps2Geom, cancellationToken: Token));
        Assert.True(Thps4Ps2CollisionSources.TryRead(source, source.EntryName, Token,
            out var composition, out var components));
        Assert.NotNull(composition);
        Assert.Same(source, composition.Main);
        Assert.Equal(count, components!.Count);
        Assert.Equal(1, cursor.Position);
        cursor.Position = 0;
        Assert.Equal(first, cursor.ReadByte());

        var plain = Parse(source, false);
        var packed = Parse(source, true);
        var extracted = Parse(new FileSystemAssetSource(loose), true);
        var bindings = packed.NativeMetadata.OfType<Thps4Ps2CollisionOverlayMetadata>().ToArray();
        var overlays = packed.NativeMetadata.OfType<CollisionOverlayRenderMetadata>().ToArray();
        Assert.Equal(count, bindings.Length);
        Assert.Equal(count, overlays.Length);
        Assert.Equal(extracted.NativeMetadata.OfType<Thps4Ps2CollisionOverlayMetadata>(), bindings);
        Assert.Equal(extracted.TriangleCount, packed.TriangleCount);
        Assert.Equal(plain.TriangleCount + overlays.Sum(static item => item.TriangleCount), packed.TriangleCount);
        Assert.Equal(plain.Meshes.Count + count, packed.Meshes.Count);
        Assert.Equal(plain.Textures.Count, packed.Textures.Count);
        Assert.Empty(plain.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
        for (var index = 0; index < plain.Meshes.Count; index++)
        {
            Assert.Equal(plain.Meshes[index].Name, packed.Meshes[index].Name);
            Assert.Equal(plain.Meshes[index].Primitives.Count, packed.Meshes[index].Primitives.Count);
            for (var draw = 0; draw < plain.Meshes[index].Primitives.Count; draw++)
            {
                var expected = plain.Meshes[index].Primitives[draw];
                var actual = packed.Meshes[index].Primitives[draw];
                Assert.Equal(expected.Indices, actual.Indices);
                Assert.Equal(expected.Vertices, actual.Vertices);
            }
        }

        for (var index = 0; index < count; index++)
        {
            var expected = Assert.Single(extracted.Meshes[extracted.Meshes.Count - count + index].Primitives);
            var actual = Assert.Single(packed.Meshes[plain.Meshes.Count + index].Primitives);
            Assert.Equal(expected.Indices, actual.Indices);
            Assert.Equal(expected.Vertices, actual.Vertices);
            Assert.Equal(count == 2 && index == 0, bindings[index].IsDictionary);
            Assert.True(bindings[index].MatchedRenderObjects > 0);
        }

        // Append is idempotent, and the filesystem remains the caller's after parsing.
        Assert.False(CollisionOverlayResolver.TryPopulate(packed, source, source.EntryName,
            ModelSourceKind.Ps2Geom, cancellationToken: Token));
        using var after = source.OpenRead(Token);
        Assert.Equal(first, after.ReadByte());
    }

    [CorpusTheory]
    [InlineData("missing-main")]
    [InlineData("duplicate-main")]
    [InlineData("external-main")]
    [InlineData("wrong-payload")]
    [InlineData("wrong-render")]
    [InlineData("missing-shell")]
    [InlineData("duplicate-manifest")]
    [InlineData("trailing-manifest")]
    public void DamagedOwnedPackageNeverFallsBackOrPublishesPartialEditor(string damage)
    {
        using var fixture = CreateEditorFixture();
        // Establish a valid archive independently of the negative mutation.
        using (var original = OpenFixture(fixture))
        {
            var source = Source(original.Backend, "levels/sk4ed/sk4ed.geom.ps2");
            Assert.True(Thps4Ps2CollisionSources.TryRead(source, source.EntryName, Token, out _, out var components));
            Assert.Equal(2, components!.Count);
        }

        var main = fixture.Entries.FindIndex(static entry => entry.Name.Equals("pre/sk4edcol.pre", StringComparison.OrdinalIgnoreCase));
        var shell = fixture.Entries.FindIndex(static entry => entry.Name.Equals("pre/sk4ed_shellcol.pre", StringComparison.OrdinalIgnoreCase));
        var manifest = fixture.Entries.FindIndex(static entry => entry.Name == "scripts/levels.qb");
        switch (damage)
        {
            case "missing-main":
                fixture.Entries[main] = fixture.Entries[main] with { Name = "unrelated/sk4edcol.pre" };
                break;
            case "duplicate-main":
                fixture.Entries.Add(fixture.Entries[main] with { Name = "PRE/SK4EDCOL.PRE" });
                break;
            case "external-main":
                fixture.Entries[main] = fixture.Entries[main] with { External = true };
                break;
            case "wrong-payload":
                fixture.Entries[main] = fixture.Entries[main] with { Bytes = fixture.Entries[shell].Bytes };
                break;
            case "wrong-render":
                var render = fixture.Entries.FindIndex(static entry => entry.Name == "levels/sk4ed/sk4ed.geom.ps2");
                var other = fixture.Entries.Find(static entry => entry.Name == "levels/sk4ed_shell/sk4ed_shell.geom.ps2");
                Assert.NotNull(other);
                fixture.Entries[render] = fixture.Entries[render] with { Bytes = other.Bytes };
                break;
            case "missing-shell":
                fixture.Entries[shell] = fixture.Entries[shell] with { Name = "unrelated/sk4ed_shellcol.pre" };
                break;
            case "duplicate-manifest":
                fixture.Entries.Add(fixture.Entries[manifest] with { Name = "Scripts/Levels.qb" });
                break;
            case "trailing-manifest":
                fixture.Entries[manifest] = fixture.Entries[manifest] with { Bytes = [.. fixture.Entries[manifest].Bytes, 0] };
                break;
        }

        using var damaged = OpenFixture(fixture);
        var selected = Source(damaged.Backend, "levels/sk4ed/sk4ed.geom.ps2");
        var document = Parse(selected, false);
        var meshes = document.Meshes.ToArray();
        var materials = document.Materials.ToArray();
        var metadata = document.NativeMetadata.ToArray();
        var triangles = document.TriangleCount;
        Assert.False(Thps4Ps2CollisionSources.TryRead(selected, selected.EntryName, Token,
            out var composition, out var parsed));
        Assert.Null(composition);
        Assert.Null(parsed);
        Assert.False(CollisionOverlayResolver.HasSupportedCompanion(
            selected, selected.EntryName, ModelSourceKind.Ps2Geom, cancellationToken: Token));
        Assert.False(CollisionOverlayResolver.TryPopulate(document, selected, selected.EntryName,
            ModelSourceKind.Ps2Geom, cancellationToken: Token));
        Assert.Equal(meshes, document.Meshes);
        Assert.Equal(materials, document.Materials);
        Assert.Equal(metadata, document.NativeMetadata);
        Assert.Equal(triangles, document.TriangleCount);
        using var stillOwned = selected.OpenRead(Token);
        Assert.True(stillOwned.ReadByte() >= 0);
    }

    [CorpusFact]
    public void SelectionIdentitySkyAndCancellationCannotAcquireCollision()
    {
        using var fixture = CreateEditorFixture();
        using var archive = OpenFixture(fixture);
        var source = Source(archive.Backend, "levels/sk4ed/sk4ed.geom.ps2");
        var entry = source.Entry;
        var foreign = new ArchiveAssetSource(archive.Backend, new ArchiveEntry
        {
            Name = entry.Name,
            Directory = entry.Directory,
            Size = entry.Size,
            Offset = entry.Offset
        });
        Assert.False(Thps4Ps2CollisionSources.TryRead(foreign, foreign.EntryName, Token, out _, out _));
        Assert.False(Thps4Ps2CollisionSources.TryRead(source, "other.geom.ps2", Token, out _, out _));
        Assert.True(Thps4Ps2CollisionSources.TryRead(source, source.EntryName, Token, out var composition, out _));
        var shell = Assert.IsType<ArchiveAssetSource>(composition!.Shell);
        Assert.False(CollisionOverlayResolver.HasSupportedCompanion(
            shell, shell.EntryName, ModelSourceKind.Ps2Geom, cancellationToken: Token));
        if (composition.Sky is { } sky)
        {
            Assert.False(CollisionOverlayResolver.HasSupportedCompanion(
                sky, sky.EntryName, ModelSourceKind.Ps2Geom, cancellationToken: Token));
        }

        var document = Parse(source, false);
        var meshes = document.Meshes.ToArray();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => Thps4Ps2CollisionSources.TryRead(
            source, source.EntryName, cancelled.Token, out _, out _));
        Assert.Throws<OperationCanceledException>(() => CollisionOverlayResolver.HasSupportedCompanion(
            source, source.EntryName, ModelSourceKind.Ps2Geom, cancellationToken: cancelled.Token));
        Assert.Throws<OperationCanceledException>(() => CollisionOverlayResolver.TryPopulate(
            document, source, source.EntryName, ModelSourceKind.Ps2Geom, cancellationToken: cancelled.Token));
        Assert.Equal(meshes, document.Meshes);
        Assert.Empty(document.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
        using var stillOwned = source.OpenRead(Token);
        Assert.True(stillOwned.ReadByte() >= 0);
    }

    private static ModelDocument Parse(AssetSource source, bool collision) => new MeshModelParser().Parse(new MeshImportRequest
    {
        Source = source,
        FileName = source.EntryName,
        OutputStem = "park",
        SourceKind = ModelSourceKind.Ps2Geom,
        IncludeCollisionOverlay = collision,
        CancellationToken = Token
    });

    private string FindLoose(string owner)
    {
        var matches = paths.FindSampleFiles(Build, owner + ".geom.ps2").Where(path =>
            path.Replace('\\', '/').EndsWith($"/SKATE4/Levels/{owner}/{owner}.geom.ps2", StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray();
        Assert.SkipWhen(matches.Length != 1, $"THPS4 PS2 {owner} source is unavailable");
        return matches[0];
    }

    private Fixture CreateEditorFixture()
    {
        Assert.True(Thps4Ps2LevelManifest.TryResolveCollision(FindLoose("sk4ed"), out var resolved, Token));
        Assert.NotNull(resolved);
        var composition = resolved.Composition;
        var entries = new List<Member>
        {
            new("scripts/levels.qb", File.ReadAllBytes(composition.ManifestPath)),
            new("pre/" + Path.GetFileName(resolved.MainPackagePath), File.ReadAllBytes(resolved.MainPackagePath)),
            new("pre/" + Path.GetFileName(resolved.OuterShellPackagePath!), File.ReadAllBytes(resolved.OuterShellPackagePath!))
        };
        AddScene(composition.ManifestEntry.LevelName, composition.LevelScenePath);
        AddScene(composition.ManifestEntry.SkyName, composition.SkyScenePath);
        AddScene(composition.ManifestEntry.OuterShellName, composition.OuterShellScenePath);
        return new Fixture(FindOutputRoot(), entries);

        void AddScene(string? owner, string? path)
        {
            if (owner != null && path != null)
            {
                entries.Add(new Member($"levels/{owner}/{owner}.geom.ps2", File.ReadAllBytes(path)));
            }
        }
    }

    private static string FindOutputRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "src", "NeversoftMultitool"))
                && Directory.Exists(Path.Combine(directory.FullName, "tests", "NeversoftMultitool.Tests")))
            {
                return Path.Combine(directory.FullName, "TestOutput");
            }
        }

        throw new DirectoryNotFoundException("Could not locate the repository TestOutput directory.");
    }

    private static ArchiveAssetSource Source(ArchiveAssetBackend backend, string path) =>
        new(backend, Assert.Single(backend.Entries, entry => entry.FullName.Replace('\\', '/').Equals(path, StringComparison.OrdinalIgnoreCase)));

    private static OwnedArchive OpenFixture(Fixture fixture)
    {
        fixture.Write();
        return new OwnedArchive(ArchiveAssetBackend.TryOpen(Path.Combine(fixture.DirectoryPath, "SKATE4.WAD"))
            ?? throw new InvalidDataException("Fixture WAD was not recognized."));
    }

    private sealed class OwnedArchive(ArchiveAssetBackend backend) : IDisposable
    {
        internal ArchiveAssetBackend Backend { get; } = backend;
        public void Dispose() => Backend.FileSystem.Dispose();
    }

    private sealed record Member(string Name, byte[] Bytes, bool External = false);

    private sealed class Fixture : IDisposable
    {
        private readonly string _outputRoot;

        internal Fixture(string outputRoot, List<Member> entries)
        {
            _outputRoot = Path.GetFullPath(outputRoot);
            DirectoryPath = Path.Combine(_outputRoot, "nmt-thps4-archive-collision-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DirectoryPath);
            Entries = entries;
        }

        internal string DirectoryPath { get; }
        internal List<Member> Entries { get; }

        internal void Write()
        {
            using var wad = File.Create(Path.Combine(DirectoryPath, "SKATE4.WAD"));
            using var hed = File.Create(Path.Combine(DirectoryPath, "SKATE4.HED"));
            using var writer = new BinaryWriter(hed, Encoding.ASCII, true);
            foreach (var entry in Entries)
            {
                // The original offset/size/name HED grammar retains NO_WAD explicitly.
                writer.Write(checked((uint)wad.Position));
                writer.Write(checked((uint)entry.Bytes.Length) | (entry.External ? 0x80000000u : 0u));
                writer.Write(Encoding.ASCII.GetBytes(entry.Name + "\0"));
                writer.Write(new byte[(4 - hed.Position % 4) % 4]);
                wad.Write(entry.Bytes);
            }

            writer.Write(uint.MaxValue);
        }

        public void Dispose()
        {
            Assert.Equal(_outputRoot, Path.GetDirectoryName(Path.GetFullPath(DirectoryPath)));
            Directory.Delete(DirectoryPath, true);
        }
    }
}
