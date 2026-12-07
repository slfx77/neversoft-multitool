using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Pins Spider-Man Windows' authored environment/background ownership.
///     Sixty-seven *_G.psx files own an exact same-stem v2.1 TRG; zArt_G is
///     unregistered residue. Eleven AUTOEXEC scripts select a different bank,
///     but ten environments already carry an equivalent same-stem sky copy.
///     L1A2a is the sole missing composition and borrows only L1A2_O's three
///     BackgroundCreate meshes — never that donor bank's gameplay props.
/// </summary>
public sealed class SpiderManWindowsLevelSkyCompositionTests(TestPaths paths)
{
    private static readonly char[] PathSeparators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];

    private const string Build = "Spider-Man (2001-8-20, PC - Final)";

    [Fact]
    public void OwnerSelector_RequiresOneExactCaseFoldedName()
    {
        var accepted = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "L1A2_O.psx"
        };

        Assert.Equal(
            Path.Combine("owner", "L1A2_O.psx"),
            MeshCompanionResolver.SelectUniqueOwnedPsxCompanionPath(
                [Path.Combine("owner", "L1A2_O.psx")],
                accepted,
                TestContext.Current.CancellationToken));
        Assert.Null(MeshCompanionResolver.SelectUniqueOwnedPsxCompanionPath(
            [
                Path.Combine("owner", "L1A2_O.psx"),
                Path.Combine("owner", "l1a2_o.PSX")
            ],
            accepted,
            TestContext.Current.CancellationToken));
        Assert.Null(MeshCompanionResolver.SelectUniqueOwnedPsxCompanionPath(
            [Path.Combine("owner", "L1A2.dat")],
            accepted,
            TestContext.Current.CancellationToken));
    }

    [CorpusFact]
    public void Resolver_RequiresTheSelectedSourceAndExactV21Authorship()
    {
        var variantPath = Find("L1A2a_G.psx");
        var ordinaryPath = Find("L1A2_G.psx");
        var residuePath = Find("zArt_G.psx");
        Assert.SkipWhen(
            variantPath == null || ordinaryPath == null || residuePath == null,
            "Spider-Man Windows L1A2/L1A2a/zArt fixtures are unavailable");

        var variantSource = new FileSystemAssetSource(variantPath);
        Assert.True(MeshCompanionResolver.TryResolvePsxLevelCompanions(
            variantSource, variantSource.EntryName, out var variantCompanions));
        Assert.True(MeshCompanionResolver.TryResolvePsxAlternateAuthoredSkyBank(
            variantSource,
            variantSource.EntryName,
            variantCompanions.BankCompanionName,
            out var resolution,
            TestContext.Current.CancellationToken));
        Assert.Equal("L1A2_O.psx", resolution.BankCompanionName, true);
        Assert.Equal(2, resolution.Trigger.VersionMajor);
        Assert.Equal(1, resolution.Trigger.VersionMinor);
        Assert.NotEmpty(resolution.BankBytes);

        // A direct caller cannot borrow the selected source's directory by
        // supplying another geometry name.
        Assert.False(MeshCompanionResolver.TryResolvePsxAlternateAuthoredSkyBank(
            variantSource,
            "LFA10_G.psx",
            "LFA10_O.psx",
            out _,
            TestContext.Current.CancellationToken));

        var ordinarySource = new FileSystemAssetSource(ordinaryPath);
        Assert.False(MeshCompanionResolver.TryResolvePsxAlternateAuthoredSkyBank(
            ordinarySource,
            ordinarySource.EntryName,
            "L1A2_O.psx",
            out _,
            TestContext.Current.CancellationToken));

        var residueSource = new FileSystemAssetSource(residuePath);
        Assert.False(MeshCompanionResolver.TryResolvePsxAlternateAuthoredSkyBank(
            residueSource,
            residueSource.EntryName,
            "zArt_O.psx",
            out _,
            TestContext.Current.CancellationToken));

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            MeshCompanionResolver.TryResolvePsxAlternateAuthoredSkyBank(
                variantSource,
                variantSource.EntryName,
                variantCompanions.BankCompanionName,
                out _,
                cancelled.Token));
    }

    [CorpusFact]
    public void L1A2a_AddsExactlyTheThreeAuthoredSkyMeshesAndNoDonorProps()
    {
        var path = Find("L1A2a_G.psx");
        Assert.SkipWhen(path == null, "Spider-Man Windows L1A2a_G.psx is unavailable");

        var parser = new MeshModelParser();
        var main = Parse(parser, path, false);
        var composed = Parse(parser, path, true);
        var skyMeshes = SkyMeshes(composed);
        var skyTriangles = TriangleCount(skyMeshes);

        Assert.Equal(4_437, main.TriangleCount);
        Assert.Equal(3, skyMeshes.Length);
        Assert.Equal(513, skyTriangles);
        // Before this sky-only fallback, L1A2a's existing main/items path was
        // 5,077 triangles. Keeping that non-sky total proves L1A2_O's ordinary
        // props and pickups were not imported with its background models.
        Assert.Equal(5_077, composed.TriangleCount - skyTriangles);
        Assert.Equal(5_590, composed.TriangleCount);
        Assert.Single(composed.NativeMetadata.OfType<PsxSkyBackdropMetadata>());
        Assert.All(skyMeshes.SelectMany(static mesh => mesh.Primitives), primitive =>
            Assert.Single(primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>()));

        var (glbBytes, triangles) = ModelExportService.BuildGlbBytes(composed);
        Assert.NotNull(glbBytes);
        Assert.Equal(composed.TriangleCount, triangles);
        Assert.Equal("glTF", Encoding.ASCII.GetString(glbBytes, 0, 4));
        var glb = ModelRoot.ReadGLB(new MemoryStream(glbBytes));
        Assert.Equal(3, glb.LogicalMeshes.Count(static mesh =>
            mesh.Name?.StartsWith("sky__", StringComparison.Ordinal) == true));
    }

    [CorpusFact]
    public void MissingMalformedAndAmbiguousAlternateBankFailOpenToTheSameMainAndBackdrop()
    {
        var mainPath = Find("L1A2a_G.psx");
        var triggerPath = Find("L1A2a_T.trg");
        var textureLibraryPath = Find("L1A2a_L.psx");
        var alternateBankPath = Find("L1A2_O.psx");
        Assert.SkipWhen(
            mainPath == null || triggerPath == null || textureLibraryPath == null
            || alternateBankPath == null,
            "Spider-Man Windows L1A2a main/TRG/library/bank fixtures are unavailable");

        using var temp = new TempDirectory();
        var copiedMain = Path.Combine(temp.Path, "L1A2a_G.psx");
        Copy(mainPath, copiedMain);
        Copy(triggerPath, Path.Combine(temp.Path, "L1A2a_T.trg"));
        Copy(textureLibraryPath, Path.Combine(temp.Path, "L1A2a_L.psx"));

        var parser = new MeshModelParser();
        var missing = Parse(parser, copiedMain, true);
        Assert.Equal(4_437, missing.TriangleCount);
        Assert.Empty(SkyMeshes(missing));
        Assert.Single(missing.NativeMetadata.OfType<PsxSkyBackdropMetadata>());

        File.WriteAllBytes(Path.Combine(temp.Path, "L1A2_O.psx"),
            [0x06, 0x00, 0x00, 0x00]);
        var malformed = Parse(parser, copiedMain, true);
        Assert.Equal(missing.TriangleCount, malformed.TriangleCount);
        Assert.Equal(
            missing.Meshes.Select(static mesh => mesh.Name),
            malformed.Meshes.Select(static mesh => mesh.Name));
        Assert.Equal(
            missing.Materials.Select(static material => material.Name),
            malformed.Materials.Select(static material => material.Name));
        Assert.Empty(SkyMeshes(malformed));
        Assert.Single(malformed.NativeMetadata.OfType<PsxSkyBackdropMetadata>());

        var (missingGlb, missingTriangles) = ModelExportService.BuildGlbBytes(missing);
        var (malformedGlb, malformedTriangles) = ModelExportService.BuildGlbBytes(malformed);
        Assert.NotNull(missingGlb);
        Assert.NotNull(malformedGlb);
        Assert.Equal(missingTriangles, malformedTriangles);
        Assert.Equal(missingGlb, malformedGlb);

        // A WAD can represent the case-folded duplicate that NTFS cannot.
        // Both bank entries occupy the selected geometry's exact owner scope,
        // so ownership is ambiguous and the optional sky must fail open.
        var wadPath = BuildWadOnDisk(
            temp.Path,
            ("L1A2a_G.psx", File.ReadAllBytes(mainPath)),
            ("L1A2a_T.trg", File.ReadAllBytes(triggerPath)),
            ("L1A2a_L.psx", File.ReadAllBytes(textureLibraryPath)),
            ("L1A2_O.psx", File.ReadAllBytes(alternateBankPath)),
            ("l1a2_o.PSX", File.ReadAllBytes(alternateBankPath)));
        var backend = ArchiveAssetBackend.TryOpen(wadPath);
        Assert.NotNull(backend);
        using var archive = backend.FileSystem;
        var mainEntry = backend.FindEntry("L1A2a_G.psx");
        Assert.NotNull(mainEntry);
        var ambiguous = Parse(
            parser,
            new ArchiveAssetSource(backend, mainEntry),
            true);
        Assert.Equal(missing.TriangleCount, ambiguous.TriangleCount);
        Assert.Empty(SkyMeshes(ambiguous));
        Assert.Single(ambiguous.NativeMetadata.OfType<PsxSkyBackdropMetadata>());
        var (ambiguousGlb, ambiguousTriangles) = ModelExportService.BuildGlbBytes(ambiguous);
        Assert.NotNull(ambiguousGlb);
        Assert.Equal(missingTriangles, ambiguousTriangles);
        Assert.Equal(missingGlb, ambiguousGlb);
    }

    [CorpusFact]
    public void Corpus_AllSixtySevenAuthoredEnvironmentsAndZArtHaveExactSkyOutcome()
    {
        var allGeometry = paths.FindSampleFiles(Build, "*_G.psx")
            .Where(static path => Path.GetDirectoryName(path)?
                .Replace('\\', '/')
                .EndsWith("/Setup/data/data", StringComparison.OrdinalIgnoreCase) == true)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Assert.SkipWhen(allGeometry.Length == 0,
            "Spider-Man Windows extracted environment corpus is unavailable");
        Assert.Equal(68, allGeometry.Length);

        var authored = new List<string>();
        var residue = new List<string>();
        foreach (var path in allGeometry)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            var source = new FileSystemAssetSource(path);
            if (MeshCompanionResolver.TryResolvePsxInlineCollisionLevel(
                    source, source.EntryName, out _))
            {
                authored.Add(path);
            }
            else
            {
                residue.Add(path);
            }
        }

        Assert.Equal(67, authored.Count);
        Assert.Equal("zArt_G.psx", Path.GetFileName(Assert.Single(residue)), true);

        long mainTriangles = 0;
        long skyTriangles = 0;
        var skyDocuments = 0;
        var skyMeshCount = 0;
        var backdropDocuments = 0;
        var alternateBankOwners = 0;
        var parser = new MeshModelParser();
        foreach (var path in authored)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            var main = Parse(parser, path, false);
            var composed = Parse(parser, path, true);
            var skies = SkyMeshes(composed);

            mainTriangles += main.TriangleCount;
            skyTriangles += TriangleCount(skies);
            skyMeshCount += skies.Length;
            if (skies.Length > 0)
            {
                skyDocuments++;
            }

            var backdrops = composed.NativeMetadata.OfType<PsxSkyBackdropMetadata>().Count();
            Assert.InRange(backdrops, 0, 1);
            backdropDocuments += backdrops;
            Assert.All(skies.SelectMany(static mesh => mesh.Primitives), primitive =>
                Assert.Single(primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>()));

            var source = new FileSystemAssetSource(path);
            Assert.True(MeshCompanionResolver.TryResolvePsxLevelCompanions(
                source, source.EntryName, out var companions));
            if (MeshCompanionResolver.TryResolvePsxAlternateAuthoredSkyBank(
                    source,
                    source.EntryName,
                    companions.BankCompanionName,
                    out _,
                    TestContext.Current.CancellationToken))
            {
                alternateBankOwners++;
            }

            // Every authored environment must reach an actual GLB, not merely
            // a populated in-memory IR.
            var (glbBytes, glbTriangles) = ModelExportService.BuildGlbBytes(composed);
            Assert.NotNull(glbBytes);
            Assert.Equal(composed.TriangleCount, glbTriangles);
            Assert.Equal("glTF", Encoding.ASCII.GetString(glbBytes, 0, 4));
        }

        Assert.Equal(11, alternateBankOwners);
        // 182,718 until 2026-12-07. The trigger command sizes were corrected then, so restart lists that were
        // read out of step now give their real visibility commands (l8a1's 'WareTransA' range, which a
        // mis-sized 0xB8 had swallowed) and lose phantom ones read out of 0xC7 data (L6A2, l8a3).
        Assert.Equal(182_574, mainTriangles);
        Assert.Equal(25, skyDocuments);
        Assert.Equal(55, skyMeshCount);
        Assert.Equal(8_515, skyTriangles);
        Assert.Equal(191_089, mainTriangles + skyTriangles);
        Assert.Equal(57, backdropDocuments);

        var zArtPath = Assert.Single(residue);
        var zArtSource = new FileSystemAssetSource(zArtPath);
        Assert.False(MeshCompanionResolver.TryResolvePsxInlineCollisionLevel(
            zArtSource, zArtSource.EntryName, out _));
        var zArtMain = Parse(parser, zArtPath, false);
        var zArtWithObjects = Parse(parser, zArtPath, true);
        Assert.Equal(442, zArtMain.TriangleCount);
        Assert.Equal(474, zArtWithObjects.TriangleCount);
        Assert.Empty(SkyMeshes(zArtWithObjects));
        Assert.Empty(zArtWithObjects.NativeMetadata.OfType<PsxSkyBackdropMetadata>());
        var (zArtGlb, zArtTriangles) = ModelExportService.BuildGlbBytes(zArtWithObjects);
        Assert.NotNull(zArtGlb);
        Assert.Equal(zArtWithObjects.TriangleCount, zArtTriangles);
        Assert.Equal("glTF", Encoding.ASCII.GetString(zArtGlb, 0, 4));
    }

    [CorpusFact]
    public void AlternateSkyFallback_IsContentBoundAcrossEveryStagedPsxLineageBuild()
    {
        Assert.SkipWhen(paths.SampleBuildsDir == null,
            "Extracted PSX-lineage builds are unavailable");

        const string psxPrototype = "Spider-Man (2000-6-12, PSX - Prototype)";
        const string psxFinal = "Spider-Man (2000-9-1, PSX - Final)";
        const string dcPrototype = "Spider-Man (2001-1-16, DC - Prototype)";
        const string windowsFinal = "Spider-Man (2001-8-20, PC - Final)";
        var candidates = Directory.EnumerateDirectories(paths.SampleBuildsDir!)
            .Where(build =>
            {
                var buildName = Path.GetFileName(build);
                return buildName.Contains("PSX", StringComparison.OrdinalIgnoreCase)
                       || buildName.Equals(dcPrototype, StringComparison.Ordinal)
                       || buildName.Equals(windowsFinal, StringComparison.Ordinal);
            })
            .SelectMany(static build =>
                Directory.EnumerateFiles(build, "*", SearchOption.AllDirectories)
                    .Where(static path =>
                        Path.GetExtension(path).Equals(".psx", StringComparison.OrdinalIgnoreCase)
                        && Path.GetFileNameWithoutExtension(path)
                            .EndsWith("_g", StringComparison.OrdinalIgnoreCase)))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Assert.Equal(444, candidates.Length);

        var qualified = new List<(string Build, string FileName, string Path)>();
        foreach (var path in candidates)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            var source = new FileSystemAssetSource(path);
            if (MeshCompanionResolver.TryResolvePsxLevelCompanions(
                    source, source.EntryName, out var companions)
                && MeshCompanionResolver.TryResolvePsxAlternateAuthoredSkyBank(
                    source,
                    source.EntryName,
                    companions.BankCompanionName,
                    out _,
                    TestContext.Current.CancellationToken))
            {
                var relative = Path.GetRelativePath(paths.SampleBuildsDir!, path);
                qualified.Add((
                    relative.Split(PathSeparators)[0],
                    Path.GetFileName(path),
                    path));
            }
        }

        string[] fullAlternateSet =
        [
            "DEM4_G.PSX", "L1A2A_G.PSX",
            "LFA10_G.PSX", "LFA11_G.PSX", "LFA12_G.PSX",
            "LFA13_G.PSX", "LFA14_G.PSX", "LFA15_G.PSX",
            "LFA16_G.PSX", "LFA17_G.PSX", "LFA18_G.PSX"
        ];
        var expectedQualified = new[] { psxPrototype, psxFinal, windowsFinal }
            .SelectMany(build => fullAlternateSet.Select(fileName => $"{build}|{fileName}"))
            .Append($"{dcPrototype}|L1A2A_G.PSX")
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(expectedQualified, qualified
            .Select(static item => $"{item.Build}|{item.FileName.ToUpperInvariant()}")
            .Order(StringComparer.Ordinal));

        // Resolve qualification is deliberately broader than activation. The
        // alternate bank remains a fallback: compare the normal path with an
        // otherwise identical source that exposes companions but no owner path,
        // which makes only the strict alternate-owner resolver unavailable.
        var parser = new MeshModelParser();
        var activations = new List<string>();
        foreach (var item in qualified)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            var source = new FileSystemAssetSource(item.Path);
            var ordinary = Parse(
                parser, new CompanionOnlyAssetSource(source), true);
            var composed = Parse(parser, source, true);
            var ordinarySky = SkyMeshes(ordinary);
            var composedSky = SkyMeshes(composed);
            var meshDelta = composedSky.Length - ordinarySky.Length;
            var triangleDelta = TriangleCount(composedSky) - TriangleCount(ordinarySky);
            Assert.Equal(triangleDelta, composed.TriangleCount - ordinary.TriangleCount);
            if (meshDelta == 0 && triangleDelta == 0)
            {
                continue;
            }

            Assert.True(meshDelta > 0);
            Assert.True(triangleDelta > 0);
            Assert.All(composedSky.SelectMany(static mesh => mesh.Primitives), primitive =>
                Assert.Single(primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>()));
            var (ordinaryGlbBytes, ordinaryGlbTriangles) =
                ModelExportService.BuildGlbBytes(ordinary);
            var (glbBytes, glbTriangles) = ModelExportService.BuildGlbBytes(composed);
            Assert.NotNull(ordinaryGlbBytes);
            Assert.NotNull(glbBytes);
            Assert.Equal(ordinary.TriangleCount, ordinaryGlbTriangles);
            Assert.Equal(composed.TriangleCount, glbTriangles);
            Assert.Equal("glTF", Encoding.ASCII.GetString(glbBytes, 0, 4));
            var ordinaryGlb = ModelRoot.ReadGLB(new MemoryStream(ordinaryGlbBytes));
            var composedGlb = ModelRoot.ReadGLB(new MemoryStream(glbBytes));
            Assert.Equal(3, composedGlb.LogicalMeshes.Count - ordinaryGlb.LogicalMeshes.Count);
            Assert.Equal(3, composedGlb.LogicalMeshes.Count(static mesh =>
                                mesh.Name?.StartsWith("sky__", StringComparison.Ordinal) == true)
                            - ordinaryGlb.LogicalMeshes.Count(static mesh =>
                                mesh.Name?.StartsWith("sky__", StringComparison.Ordinal) == true));
            activations.Add(
                $"{item.Build}|{item.FileName.ToUpperInvariant()}|+{meshDelta} meshes|+{triangleDelta} triangles");
        }

        Assert.Equal(
            new[] { psxPrototype, psxFinal, dcPrototype, windowsFinal }
                .Select(build =>
                    $"{build}|L1A2A_G.PSX|+3 meshes|+513 triangles"),
            activations);
    }

    private string? Find(string fileName)
    {
        var matches = paths.FindSampleFiles(Build, fileName)
            .Where(static path => Path.GetDirectoryName(path)?
                .Replace('\\', '/')
                .EndsWith("/Setup/data/data", StringComparison.OrdinalIgnoreCase) == true)
            .Take(2)
            .ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private static ModelDocument Parse(
        MeshModelParser parser,
        string path,
        bool includeLevelObjects)
    {
        var source = new FileSystemAssetSource(path);
        return Parse(parser, source, includeLevelObjects);
    }

    private static ModelDocument Parse(
        MeshModelParser parser,
        AssetSource source,
        bool includeLevelObjects)
    {
        return parser.Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = Path.GetFileNameWithoutExtension(source.EntryName),
            SourceKind = ModelSourceKind.Psx,
            IncludeLevelObjects = includeLevelObjects,
            CancellationToken = TestContext.Current.CancellationToken
        });
    }

    private static ModelMesh[] SkyMeshes(ModelDocument document)
    {
        return document.Meshes
            .Where(static mesh => mesh.Name.StartsWith("sky__", StringComparison.Ordinal))
            .ToArray();
    }

    private static int TriangleCount(IEnumerable<ModelMesh> meshes)
    {
        return meshes.Sum(static mesh =>
            mesh.Primitives.Sum(static primitive => primitive.TriangleCount));
    }

    private static void Copy(string source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(source, destination);
    }

    private static string BuildWadOnDisk(
        string directory,
        params (string Name, byte[] Data)[] files)
    {
        using var wad = new MemoryStream();
        using var hed = new MemoryStream();
        using var hedWriter = new BinaryWriter(hed);
        foreach (var (name, data) in files)
        {
            var offset = (uint)wad.Length;
            wad.Write(data);
            hedWriter.Write(Encoding.ASCII.GetBytes(name + "\0"));
            var padding = (4 - hed.Length % 4) % 4;
            hedWriter.Write(new byte[padding]);
            hedWriter.Write(offset);
            hedWriter.Write((uint)data.Length);
        }

        hedWriter.Write((byte)0xFF);
        var wadPath = Path.Combine(directory, "ambiguous.WAD");
        File.WriteAllBytes(wadPath, wad.ToArray());
        File.WriteAllBytes(Path.Combine(directory, "ambiguous.HED"), hed.ToArray());
        return wadPath;
    }

    private sealed class CompanionOnlyAssetSource(FileSystemAssetSource source) : AssetSource
    {
        public override string DisplayName => source.DisplayName;
        public override string EntryName => source.EntryName;

        public override byte[] ReadBytes()
        {
            return source.ReadBytes();
        }

        public override bool CompanionExists(string nameWithExtension)
        {
            return source.CompanionExists(nameWithExtension);
        }

        public override byte[]? TryReadCompanion(string nameWithExtension)
        {
            return source.TryReadCompanion(nameWithExtension);
        }

        public override byte[]? TryReadCompanion(
            string stem,
            IReadOnlyList<string> extensions,
            IReadOnlyList<string>? subdirs = null)
        {
            return source.TryReadCompanion(stem, extensions, subdirs);
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        internal TempDirectory()
        {
            Path = Directory.CreateTempSubdirectory("nmt-spider-pc-sky-").FullName;
        }

        internal string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, true);
            }
            catch
            {
                // Best-effort test cleanup only.
            }
        }
    }
}